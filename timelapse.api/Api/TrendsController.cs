using System.Data.Common;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Npgsql;
using timelapse.api.Services;
using timelapse.core.Helpers;
using timelapse.infrastructure;

namespace timelapse.api
{
    // The camera trends page (the successor to the old Razor DeviceTrends page): for every camera
    // the user's teams own (Venari staff: every camera), over a chosen range -
    // - images and telemetry per hour or per day, with battery and upload backlog,
    // - how long uploads took to arrive (ReceivedAt - Timestamp; only rows from 2026-12 on have
    //   ReceivedAt),
    // - gaps: stretches where nothing arrived from the camera ("upload" gaps, by ReceivedAt), and
    //   stretches where it recorded no telemetry at all ("recording" gaps, by Timestamp - so
    //   switched off, crashed or flat, and available for older data too).
    // The bucketing and gap-finding happen in the database: a week of a camera checking in every
    // minute is ~10,000 telemetry rows, and the Status JSON that carries ESP32 battery voltage
    // would be most of the transfer.
    [Route("api/[controller]")]
    [ApiController]
    [Authorize]
    public class TrendsController : ControllerBase
    {
        public TrendsController(AppDbContext db, AccessService access)
        {
            _db = db;
            _access = access;
        }

        private readonly AppDbContext _db;
        private readonly AccessService _access;

        public static readonly TimeSpan MaxHourlyRange = TimeSpan.FromDays(31);
        public static readonly TimeSpan MaxRange = TimeSpan.FromDays(366);
        private const int MaxGapsPerKind = 5000;
        // How late an upload can arrive and still be found by the upload-gap search (see LoadGapsAsync).
        private const int LateArrivalDays = 30;

        // IANA zone names only (e.g. Pacific/Auckland, UTC); Postgres rejects unknown ones.
        private static readonly Regex TimeZonePattern = new(@"^[A-Za-z][A-Za-z0-9_+\-]*(/[A-Za-z0-9_+\-]+){0,2}$");

        // Battery voltage (mV) out of the Status text: ESP32s send {"voltage_mv":3940,...}, Pis a
        // Python dict repr {'batteryVoltage': 3950, ...}. The leading quote keeps
        // "solar_voltage_mv" from matching. Status isn't always valid JSON (the Pi repr), so it's
        // matched as text rather than cast to jsonb.
        private const string VoltageSql = @"substring(status from '[""''](?:voltage_mv|batteryVoltage)[""'']\s*:\s*(\d{1,5})')::int";

        // Seconds from capture to arrival, floored at 0 (a board whose clock runs ahead). Null when
        // the row has no ReceivedAt - Postgres' greatest() would otherwise turn that into 0.
        private const string DelaySql =
            "(CASE WHEN received_at IS NULL THEN NULL ELSE greatest(0, extract(epoch FROM received_at - timestamp))::float8 END)";

        // from/to: UTC instants. bucket: "hour" (ranges up to 31 days) or "day". tz: the viewer's
        // IANA time zone, so day buckets start at their midnight. minGapMinutes: shortest gap
        // reported.
        [HttpGet]
        public async Task<ActionResult<object>> Get([FromQuery] DateTime from, [FromQuery] DateTime to,
            [FromQuery] string bucket = "hour", [FromQuery] string tz = "UTC",
            [FromQuery] bool includeRetired = false, [FromQuery] int minGapMinutes = 30,
            CancellationToken cancellationToken = default)
        {
            from = from.ToUniversalTime();
            to = to.ToUniversalTime();
            if (to <= from) return BadRequest(new { error = "The end of the range must be after its start." });
            if (to - from > MaxRange) return BadRequest(new { error = $"Pick a range of at most {MaxRange.TotalDays} days." });
            if (bucket != "hour" && bucket != "day") return BadRequest(new { error = "bucket must be hour or day." });
            if (bucket == "hour" && to - from > MaxHourlyRange)
                return BadRequest(new { error = $"Hourly detail covers at most {MaxHourlyRange.TotalDays} days." });
            if (!TimeZonePattern.IsMatch(tz)) return BadRequest(new { error = "Unknown time zone." });
            minGapMinutes = Math.Clamp(minGapMinutes, 5, 7 * 24 * 60);

            var devices = await _access.VisibleDevices(_db.Devices)
                .Where(d => includeRetired || !d.Retired)
                .OrderBy(d => d.Name)
                .Select(d => new
                {
                    d.Id, d.Name, d.ShortDescription, d.Retired,
                    d.SupportMode, d.MonitoringMode, d.HibernateMode, d.PowerOff, d.Service,
                    d.CameraIntervalS, d.AutoSyncPeriodS, d.SleepDuringNight, d.DaytimeStartsAtH,
                    d.DaytimeEndsAtH, d.UtcOffsetMinutes, d.LastSeenAt, d.FirmwareVersion,
                    d.OwnerTeamId, OwnerTeamName = d.OwnerTeam != null ? d.OwnerTeam.Name : null,
                })
                .ToListAsync(cancellationToken);
            var ids = devices.Select(d => d.Id).ToArray();

            var result = new TrendsResult { From = from, To = to, Bucket = bucket, TimeZone = tz, MinGapMinutes = minGapMinutes };
            var conn = (NpgsqlConnection)_db.Database.GetDbConnection();
            var opened = ids.Length > 0 && conn.State != System.Data.ConnectionState.Open;
            if (opened) await conn.OpenAsync(cancellationToken);
            try
            {
                if (ids.Length > 0)
                {
                    await LoadBucketsAsync(conn, result, ids, cancellationToken);
                    await LoadDelaysAsync(conn, result, ids, cancellationToken);
                    await LoadGapsAsync(conn, result, ids, cancellationToken);
                }
            }
            catch (PostgresException ex) when (ex.SqlState == PostgresErrorCodes.InvalidParameterValue)
            {
                // An IANA-shaped name Postgres doesn't know.
                return BadRequest(new { error = "Unknown time zone." });
            }
            finally
            {
                if (opened) await conn.CloseAsync();
            }

            return new
            {
                result.From, result.To, result.Bucket, result.TimeZone, result.MinGapMinutes,
                Devices = devices,
                result.ImageBuckets, result.TelemetryBuckets, result.Delays, result.UploadGaps, result.RecordingGaps,
            };
        }

        private NpgsqlCommand Command(NpgsqlConnection conn, string sql, int[] ids, TrendsResult r)
        {
            var cmd = new NpgsqlCommand(sql, conn);
            cmd.Parameters.AddWithValue("ids", ids);
            cmd.Parameters.AddWithValue("from", r.From);
            cmd.Parameters.AddWithValue("to", r.To);
            cmd.Parameters.AddWithValue("bucket", r.Bucket);
            cmd.Parameters.AddWithValue("tz", r.TimeZone);
            cmd.Parameters.AddWithValue("mingap", TimeSpan.FromMinutes(r.MinGapMinutes));
            cmd.Parameters.AddWithValue("late", TimeSpan.FromDays(LateArrivalDays));
            cmd.CommandTimeout = 60;
            return cmd;
        }

        private static double? D(DbDataReader r, int i) => r.IsDBNull(i) ? null : Convert.ToDouble(r.GetValue(i));
        private static int? I(DbDataReader r, int i) => r.IsDBNull(i) ? null : Convert.ToInt32(r.GetValue(i));
        private static DateTime Utc(DbDataReader r, int i) => DateTime.SpecifyKind(r.GetDateTime(i), DateTimeKind.Utc);

        private async Task LoadBucketsAsync(NpgsqlConnection conn, TrendsResult r, int[] ids, CancellationToken ct)
        {
            string imageSql = @"
                SELECT device_id, date_trunc(@bucket, timestamp, @tz) AS b, count(*),
                       count(received_at),
                       percentile_cont(0.5) WITHIN GROUP (ORDER BY " + DelaySql + @"),
                       max(" + DelaySql + @")
                FROM images
                WHERE device_id = ANY(@ids) AND timestamp >= @from AND timestamp < @to
                GROUP BY 1, 2";
            await using (var cmd = Command(conn, imageSql, ids, r))
            await using (var rd = await cmd.ExecuteReaderAsync(ct))
            {
                while (await rd.ReadAsync(ct))
                {
                    r.ImageBuckets.Add(new ImageBucket
                    {
                        DeviceId = rd.GetInt32(0), Start = Utc(rd, 1), Count = Convert.ToInt32(rd.GetInt64(2)),
                        ReceivedCount = Convert.ToInt32(rd.GetInt64(3)), MedianDelayS = D(rd, 4), MaxDelayS = D(rd, 5),
                    });
                }
            }

            string telemetrySql = $@"
                SELECT device_id, date_trunc(@bucket, timestamp, @tz) AS b, count(*),
                       min(battery_percent) FILTER (WHERE battery_percent > 0),
                       avg(battery_percent) FILTER (WHERE battery_percent > 0),
                       max(battery_percent) FILTER (WHERE battery_percent > 0),
                       min(v), avg(v), max(v),
                       max(pending_images), max(pending_telemetry),
                       count(received_at),
                       percentile_cont(0.5) WITHIN GROUP (ORDER BY {DelaySql}),
                       max({DelaySql}),
                       min(temperature_c), max(temperature_c)
                FROM (SELECT *, {VoltageSql} AS v FROM telemetry
                      WHERE device_id = ANY(@ids) AND timestamp >= @from AND timestamp < @to) t
                GROUP BY 1, 2";
            await using (var cmd = Command(conn, telemetrySql, ids, r))
            await using (var rd = await cmd.ExecuteReaderAsync(ct))
            {
                while (await rd.ReadAsync(ct))
                {
                    var b = new TelemetryBucket
                    {
                        DeviceId = rd.GetInt32(0), Start = Utc(rd, 1), Count = Convert.ToInt32(rd.GetInt64(2)),
                        BatteryPercentMin = D(rd, 3), BatteryPercentAvg = D(rd, 4), BatteryPercentMax = D(rd, 5),
                        VoltageMinMv = D(rd, 6), VoltageAvgMv = D(rd, 7), VoltageMaxMv = D(rd, 8),
                        MaxPendingImages = I(rd, 9), MaxPendingTelemetry = I(rd, 10),
                        ReceivedCount = Convert.ToInt32(rd.GetInt64(11)), MedianDelayS = D(rd, 12), MaxDelayS = D(rd, 13),
                        TemperatureMinC = I(rd, 14), TemperatureMaxC = I(rd, 15),
                    };
                    // ESP32s report 0% and leave the percentage to us - same conversion as the
                    // telemetry graph uses (VoltageToPercentageHelper).
                    if (b.BatteryPercentAvg == null && b.VoltageAvgMv is double avg && avg > 0)
                    {
                        b.BatteryPercentMin = Pct(b.VoltageMinMv);
                        b.BatteryPercentAvg = Pct(avg);
                        b.BatteryPercentMax = Pct(b.VoltageMaxMv);
                        b.BatteryPercentFromVoltage = true;
                    }
                    r.TelemetryBuckets.Add(b);
                }
            }
        }

        private static double? Pct(double? mv) =>
            mv is double v && v > 0 ? VoltageToPercentageHelper.VoltageToPercentage(v / 1000.0) : null;

        // Whole-range upload delay per camera: median, 95th percentile and worst.
        private async Task LoadDelaysAsync(NpgsqlConnection conn, TrendsResult r, int[] ids, CancellationToken ct)
        {
            string sql = @"
                SELECT 'image' AS kind, device_id, count(*),
                       percentile_cont(0.5) WITHIN GROUP (ORDER BY d), percentile_cont(0.95) WITHIN GROUP (ORDER BY d), max(d)
                FROM (SELECT device_id, " + DelaySql + @" AS d FROM images
                      WHERE device_id = ANY(@ids) AND timestamp >= @from AND timestamp < @to AND received_at IS NOT NULL) i
                GROUP BY device_id
                UNION ALL
                SELECT 'telemetry', device_id, count(*),
                       percentile_cont(0.5) WITHIN GROUP (ORDER BY d), percentile_cont(0.95) WITHIN GROUP (ORDER BY d), max(d)
                FROM (SELECT device_id, " + DelaySql + @" AS d FROM telemetry
                      WHERE device_id = ANY(@ids) AND timestamp >= @from AND timestamp < @to AND received_at IS NOT NULL) t
                GROUP BY device_id";
            await using var cmd = Command(conn, sql, ids, r);
            await using var rd = await cmd.ExecuteReaderAsync(ct);
            while (await rd.ReadAsync(ct))
            {
                r.Delays.Add(new DelaySummary
                {
                    Kind = rd.GetString(0), DeviceId = rd.GetInt32(1), Count = Convert.ToInt32(rd.GetInt64(2)),
                    MedianS = D(rd, 3), P95S = D(rd, 4), MaxS = D(rd, 5),
                });
            }
        }

        // Gaps of at least minGapMinutes between consecutive arrivals (images and telemetry
        // together) or consecutive telemetry readings. One row before the range is pulled in so a
        // gap spanning its start is found; a gap still open at the end of the range (nothing since)
        // comes back with End = null. Clipping to the range is left to the page.
        private async Task LoadGapsAsync(NpgsqlConnection conn, TrendsResult r, int[] ids, CancellationToken ct)
        {
            // received_at has no index of its own (building one on telemetry takes minutes and
            // blocks uploads), so arrivals are found by capture time, which is indexed: anything
            // that arrived in the range was captured at most LateArrivalDays before it.
            string uploadSql = @"
                WITH a AS (
                    SELECT device_id, received_at AS t FROM telemetry
                    WHERE device_id = ANY(@ids) AND timestamp >= @from - @late AND timestamp < @to
                      AND received_at >= @from AND received_at < @to
                    UNION ALL
                    SELECT device_id, received_at FROM images
                    WHERE device_id = ANY(@ids) AND timestamp >= @from - @late AND timestamp < @to
                      AND received_at >= @from AND received_at < @to
                    UNION ALL
                    -- The last arrival before the range, so a gap spanning its start is found:
                    -- the newest earlier reading or photo that had arrived by then (close enough
                    -- - a backlog arrives all at once).
                    SELECT p.device_id, p.t FROM unnest(@ids) AS d(id), LATERAL (
                        SELECT device_id, max(t) AS t FROM (
                            (SELECT device_id, received_at AS t FROM telemetry
                             WHERE device_id = d.id AND timestamp < @from AND timestamp >= @from - @late
                               AND received_at < @from
                             ORDER BY timestamp DESC LIMIT 1)
                            UNION ALL
                            (SELECT device_id, received_at FROM images
                             WHERE device_id = d.id AND timestamp < @from AND timestamp >= @from - @late
                               AND received_at < @from
                             ORDER BY timestamp DESC LIMIT 1)) x
                        GROUP BY device_id) p
                ),
                o AS (SELECT device_id, t, lag(t) OVER (PARTITION BY device_id ORDER BY t) AS prev,
                             row_number() OVER (PARTITION BY device_id ORDER BY t DESC) AS rn FROM a)
                SELECT device_id, prev, t FROM o WHERE prev IS NOT NULL AND t - prev >= @mingap
                UNION ALL
                SELECT device_id, t, NULL FROM o WHERE rn = 1 AND @to - t >= @mingap
                LIMIT " + MaxGapsPerKind;
            await ReadGapsAsync(conn, uploadSql, ids, r, r.UploadGaps, ct);

            string recordingSql = @"
                WITH a AS (
                    SELECT device_id, timestamp AS t FROM telemetry
                    WHERE device_id = ANY(@ids) AND timestamp >= @from AND timestamp < @to
                    UNION ALL
                    SELECT p.device_id, p.timestamp FROM unnest(@ids) AS d(id), LATERAL (
                        SELECT device_id, timestamp FROM telemetry
                        WHERE device_id = d.id AND timestamp < @from AND timestamp >= @from - @late
                        ORDER BY timestamp DESC LIMIT 1) p
                ),
                o AS (SELECT device_id, t, lag(t) OVER (PARTITION BY device_id ORDER BY t) AS prev,
                             row_number() OVER (PARTITION BY device_id ORDER BY t DESC) AS rn FROM a)
                SELECT device_id, prev, t FROM o WHERE prev IS NOT NULL AND t - prev >= @mingap
                UNION ALL
                SELECT device_id, t, NULL FROM o WHERE rn = 1 AND @to - t >= @mingap
                LIMIT " + MaxGapsPerKind;
            await ReadGapsAsync(conn, recordingSql, ids, r, r.RecordingGaps, ct);
        }

        private async Task ReadGapsAsync(NpgsqlConnection conn, string sql, int[] ids, TrendsResult r, List<Gap> into, CancellationToken ct)
        {
            await using var cmd = Command(conn, sql, ids, r);
            await using var rd = await cmd.ExecuteReaderAsync(ct);
            while (await rd.ReadAsync(ct))
            {
                into.Add(new Gap { DeviceId = rd.GetInt32(0), Start = Utc(rd, 1), End = rd.IsDBNull(2) ? null : Utc(rd, 2) });
            }
        }

        private class TrendsResult
        {
            public DateTime From { get; set; }
            public DateTime To { get; set; }
            public string Bucket { get; set; } = "hour";
            public string TimeZone { get; set; } = "UTC";
            public int MinGapMinutes { get; set; }
            public List<ImageBucket> ImageBuckets { get; } = new();
            public List<TelemetryBucket> TelemetryBuckets { get; } = new();
            public List<DelaySummary> Delays { get; } = new();
            public List<Gap> UploadGaps { get; } = new();
            public List<Gap> RecordingGaps { get; } = new();
        }

        public class ImageBucket
        {
            public int DeviceId { get; set; }
            public DateTime Start { get; set; }
            public int Count { get; set; }
            public int ReceivedCount { get; set; }
            public double? MedianDelayS { get; set; }
            public double? MaxDelayS { get; set; }
        }

        public class TelemetryBucket
        {
            public int DeviceId { get; set; }
            public DateTime Start { get; set; }
            public int Count { get; set; }
            public double? BatteryPercentMin { get; set; }
            public double? BatteryPercentAvg { get; set; }
            public double? BatteryPercentMax { get; set; }
            public bool BatteryPercentFromVoltage { get; set; }
            public double? VoltageMinMv { get; set; }
            public double? VoltageAvgMv { get; set; }
            public double? VoltageMaxMv { get; set; }
            public int? MaxPendingImages { get; set; }
            public int? MaxPendingTelemetry { get; set; }
            public int ReceivedCount { get; set; }
            public double? MedianDelayS { get; set; }
            public double? MaxDelayS { get; set; }
            public int? TemperatureMinC { get; set; }
            public int? TemperatureMaxC { get; set; }
        }

        public class DelaySummary
        {
            public string Kind { get; set; } = "";
            public int DeviceId { get; set; }
            public int Count { get; set; }
            public double? MedianS { get; set; }
            public double? P95S { get; set; }
            public double? MaxS { get; set; }
        }

        public class Gap
        {
            public int DeviceId { get; set; }
            public DateTime Start { get; set; }
            public DateTime? End { get; set; }
        }
    }
}
