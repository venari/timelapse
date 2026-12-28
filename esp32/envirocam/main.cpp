/**
 * @file      CameraCaptureToSDCard.ino
 * @author    Lewis He (lewishe@outlook.com)
 * @license   MIT
 * @copyright Copyright (c) 2025  ShenZhen XinYuan Electronic Technology Co., Ltd
 * @date      2025-07-13
 * @note      Sketch is only suitable for LilyGo-A7670X-S3 version,Other versions are not supported
 *      This sketch is only applicable to the
 *      1. T-A7670X-S3-Standard
 *      2. T-SIM7000G-S3-Standard
 *      3. T-SIM7080G-S3-Standard
 *      4. T-SIM7670G-S3-Standard
 *      5. T-SIM7600X-S3-Standard
 *      Other models are not supported
 *
 * */
#include <esp_camera.h>
#include <esp_log.h>
#include <esp_heap_caps.h>
#include <esp_system.h>
#include <esp_core_dump.h>
#include <esp_partition.h>
#include <math.h>
#include <Wire.h>
#include <FS.h>
#include <SD.h>
#include <WiFi.h>
#include <WiFiClientSecure.h>
#include <WebServer.h>
#include <NimBLEDevice.h>
#include <time.h>
#include <sys/time.h>
#include <esp_sntp.h>
#include <ArduinoJson.h>
#include <Preferences.h>
#include <Update.h>
#include <esp_ota_ops.h>
#include <mbedtls/sha256.h>
#include <vector>
#include <algorithm>
#include <cstdarg>

#include "utilities.h"
#include "secrets.h"
#include "ir_driver.h"
#include "ir_exposure.h"

// FIRMWARE_VERSION / FIRMWARE_BOARD, generated each build by scripts/firmware_version.py (see
// platformio.ini's extra_scripts). The fallbacks only apply to a build that skipped the script.
#if __has_include("firmware_version.h")
#include "firmware_version.h"
#endif
#ifndef FIRMWARE_VERSION
#define FIRMWARE_VERSION "unknown"
#endif
#ifndef FIRMWARE_BOARD
#define FIRMWARE_BOARD "unknown"
#endif
// Read back out of an uploaded .bin by the API (FirmwareService.ReadMarker) to learn the image's
// board and version, so it can't be filed under the wrong ones. Referenced in otaCheckBootState()
// so the linker keeps it.
const char FIRMWARE_ID_MARKER[] __attribute__((used)) = "ENVIROCAM_FW|" FIRMWARE_BOARD "|" FIRMWARE_VERSION "|";

// Tells the Arduino core (initArduino()) not to mark a freshly-installed OTA image valid on its own
// at startup - this firmware decides that itself, once the new image has reached the API on its
// first wake (see otaConfirmTrialIfPending()). Until then the image is on trial: a crash, hang or
// reset sends the bootloader back to the previous firmware.
extern "C" bool verifyRollbackLater()
{
    return true;
}

// TINY_GSM_MODEM_* is set by utilities.h based on the board #define above - must come after it.
// Used for the SIM7670G's onboard GNSS receiver (see updateGeoLocationIfDue()) and, when WiFi
// association fails, for an LTE data + TLS uplink to the API (see cellularConnect() /
// connectApiClient()). WiFi is still the preferred path whenever it's available.
#include <TinyGsmClient.h>

#if !defined(LILYGO_SIM7000G_S3_STAN) && !defined(LILYGO_SIM7080G_S3_STAN) \
    && !defined(LILYGO_SIM7670G_S3_STAN) && !defined(LILYGO_A7670X_S3_STAN)  && !defined(LILYGO_SIM7600X_S3_STAN)
#error "This sketch is only applicable to the T-A7670X-S3-Standard,T-SIM7000G-S3-Standard,T-SIM7080G-S3-Standard,T-SIM7670G-S3-Standard,T-SIM7600X-S3-Standard"
#endif

#define ENABLE_BATTERY_MON

#include <Wire.h>

#define uS_TO_S_FACTOR          1000000ULL  /* Conversion factor for micro seconds to seconds */
// #define TIME_TO_SLEEP           180          /* Time ESP32 will go to sleep (in seconds) */
// #define TIME_TO_SLEEP           10          /* Time ESP32 will go to sleep (in seconds) */
#define TIME_TO_SLEEP           60          /* Time ESP32 will go to sleep (in seconds) */
#define BATTERY_VOLTAGE_LOW     2900        // Set low voltage to sleep mode - ~5% per BATTERY_CURVE, checked
                                             // before the camera/modem draw anything, so this is close to resting
                                             // voltage rather than under load

#define WIFI_CONNECT_TIMEOUT_MS 15000       // Give up on WiFi after this long, on a network we've joined before
// ...and on one we haven't (WIFI_KNOWN_NETWORK_FILE doesn't name it) - first association with a
// new network takes longer (full channel scan, DHCP from scratch); field 2026-12-01: >15 s.
#define WIFI_NEW_NETWORK_TIMEOUT_MS 45000
#define WIFI_KNOWN_NETWORK_FILE  "/wifi_known.txt"   // SSID of the last network joined successfully
#define CELLULAR_SIM_CHECK_TIMEOUT_MS 5000  // How long to wait for AT+CPIN? to say READY before treating the SIM as missing - see cellularConnect()
// After CELLULAR_BACKOFF_THRESHOLD failed connects in a row, cellular isn't tried again for
// CELLULAR_BACKOFF_BASE_S, doubling per further failure up to CELLULAR_BACKOFF_MAX_S - see
// cellularConnect(). A failed attempt costs ~70 s awake (registration timeout); field log
// 2026-11-30 with the SIM out: 96 of them in 8 h, ~26% duty cycle for nothing.
#define CELLULAR_BACKOFF_THRESHOLD 3
#define CELLULAR_BACKOFF_BASE_S    600
#define CELLULAR_BACKOFF_MAX_S     3600
#define CELLULAR_NET_TIMEOUT_MS 60000       // Give up waiting for LTE network attach after this long
                                             // (see cellularConnect()) - only reached when WiFi failed
// Set to 0 to stop the firmware ever using the modem's cellular side - no LTE network attach, no
// data uplink, no cellular time sync (see cellularConnect()). GPS is unaffected: it still powers
// the modem on for GNSS fixes and GPS clock recovery (see updateGeoLocationIfDue()/gpsSyncTime()),
// since that's the same chip and can't be had without it. With this off, a unit that can't reach
// WiFi just queues everything on SD until it can. Added while chasing the SIM7670G power/reboot-loop
// issues - see modemPowerOn()/modemPowerOff(). Can also be overridden from platformio.ini with
// -DCELLULAR_UPLINK_ENABLED=0.
// Until we have a fix for https://github.com/Xinyuan-LilyGO/LilyGo-Modem-Series/issues/540
#ifndef CELLULAR_UPLINK_ENABLED
#define CELLULAR_UPLINK_ENABLED 1
#endif
#define NTP_SERVER              "pool.ntp.org"
#define NTP_SYNC_TIMEOUT_MS      5000       // How long connectWiFiAndSyncTime() waits for SNTP to answer
#define NTP_RESYNC_INTERVAL_S    3600       // Skip NTP on a wake whose clock was set from outside less than this long ago
#define GMT_OFFSET_SEC           0          // Adjust for local timezone
#define DAY_LIGHT_OFFSET_SEC     0          // Adjust for daylight saving

#define LAST_SYNC_FILE           "/last_sync.txt"

// Presence (contents don't matter) means "sync/upload again next boot, regardless of
// autoSyncPeriodS" - see the "5x expected" checks in uploadPendingTelemetry()/
// uploadPendingImages() and how this gets set/cleared in setup().
#define FORCE_SYNC_FILE          "/force_sync.flag"

#define TELEMETRY_DIR            "/telemetry/pending"   // Uploaded telemetry is deleted, not archived - see uploadPendingTelemetry()
#define TELEMETRY_HOLDING_DIR    "/telemetry/holding"   // Records the API rejected outright (e.g. 400) land here instead - kept for inspection, never retried

#define CAMERA_DIR               "/camera/pending"      // Uploaded images are deleted, not archived - see uploadPendingImages()
// Images captured while the clock has never been set (fresh power-on, no WiFi/LTE/GPS time yet)
// - see getDatedPath(). Deliberately outside CAMERA_DIR: they can't be uploaded until their real
// capture time is known, and keeping them out of there keeps them out of every upload scan.
// reconcileUnsyncedCaptures() moves them into CAMERA_DIR once that time can be worked out;
// anything it never can (see CLOCK_SESSION_FILE) just stays here for manual recovery.
#define UNSYNCED_CAMERA_DIR      "/camera/unsynced"
// Same idea for telemetry - see writeTelemetryFile(). Also outside TELEMETRY_DIR, for the same reason.
#define UNSYNCED_TELEMETRY_DIR   "/telemetry/unsynced"
#define UNSYNCED_OFFSET_FILE     "offset.txt"   // Per-session "real - raw" clock offset, in seconds - see onClockSyncedThisWake()
#define UNSYNCED_RECONCILE_BATCH 100            // Max renames per wake (images + telemetry) - a long outage's backlog drains over several wakes
// Running image sequence number, appended to every image's filename (see capturePhoto()). On SD,
// not RTC memory, so it keeps counting up across power loss - that's what stops a fresh power-on
// (clock back at 1970) from overwriting images an earlier unsynced run left behind.
#define IMAGE_SEQ_FILE           "/image_seq.txt"
// "<session id> <last raw clock seen>" - see updateClockSession(). A "session" is one unbroken run
// of the RTC since the last power-on: within one, the clock keeps counting up from 1970 across
// deep sleep (and soft resets), so the images it took are all a fixed offset away from real time,
// and one sync during that run is enough to recover that offset for all of them. A power loss
// restarts the clock, which is what starts a new session - and anything the previous one
// captured without ever syncing has lost its anchor for good.
#define CLOCK_SESSION_FILE       "/clock_session.txt"

#define COUNTS_FILE              "/counts.txt"  // Running pending/uploaded totals, kept up to date incrementally
                                                 // instead of scanning directories (which gets slow with thousands of files)

#define NETWORK_CONFIG_STATE_FILE "/netcfg.json"  // {"revision","dirty"} - two-way WiFi/uplink sync with the API, see syncNetworkConfig()
#define CLAIM_CODE_FILE          "/claim_code.txt"    // Claim code typed on the setup page, waiting to be sent - see submitPendingClaim()
#define CLAIM_RESULT_FILE        "/claim_result.txt"  // What happened to the last one, for the setup page
#define WIFI_CREDENTIALS_FILE    "/wifi.json"   // {"ssid","password"} set from the setup AP page - overrides secrets.cpp's WIFI_SSID/WIFI_PASSWORD when present, see readWifiCredentials()
#define CONFIG_FILE              "/config.json" // Local cache of the device config the API hands back on every upload

#define LOG_DIR                  "/logs"
#define LOG_FILE                 "/logs/envirocam.log"  // Active day's log - see rotateLogIfNeeded()
#define LOG_RETENTION_DAYS       30                      // Rotated logs older than this get deleted

#define COREDUMP_DIR             "/logs/coredumps"       // Core dumps extracted from flash, pending upload - see checkAndLogCoreDump()/uploadPendingCoreDumps()
#define LOG_UPLOAD_STATE_FILE    "/logs/log_upload_state.txt"  // "<date>,<bytes already pushed>" - see uploadPendingLogs()
#define TELEMETRY_BATCH_SCRATCH_FILE "/telemetry/batch.tmp" // JSON array staged for one api/Telemetry/Batch POST - see uploadPendingTelemetry(). Outside TELEMETRY_DIR so it's never mistaken for a pending record
#define TELEMETRY_BATCH_RECORDS  50     // Records per api/Telemetry/Batch POST (~300 bytes each); the API takes up to 500
#define LOG_UPLOAD_SCRATCH_FILE  "/logs/log_chunk.tmp"
// Staging copy of the chunk currently being uploaded - see uploadPendingLogs()

// A temporary local WiFi hotspot + status/photo web page - see runSetupApWindow() - so an
// installer can confirm the camera's working right after power-on with zero cellular/internet
// WiFi needed, which is the point: this is for exactly the low/no-connectivity sites where
// DeviceConfig::supportMode (API-driven, needs a working uplink) can't help. It only runs across
// the first few boots after a deliberate reset (battery connected, reset button, USB flash) - see
// setupApWindowsLeft / armSetupApWindows() - never costing battery on a camera that's deployed.
//
// bootCount alone isn't enough to gate this, though: a panic reset can wipe RTC memory back
// toward 0 (see resetReasonName()'s comment), and this window has a field-confirmed crash of its
// own (SoftAP's automatic ARP announce null-derefing inside the WiFi driver, shortly after
// WiFi.softAP() - see runSetupApWindow()) that could otherwise re-arm the exact same window every
// single reboot forever: crash -> bootCount wiped -> "fresh install" looks true again -> same
// window runs -> same crash. SETUP_AP_ATTEMPTS_FILE below is the safety net - unlike bootCount, a
// plain SD file survives that reset. It counts windows that were started but never finished (i.e.
// crashed): bumped before each window opens, zeroed once one closes cleanly, so after
// SETUP_AP_MAX_BOOT_COUNT crashed windows in a row the window stops opening.
//
// Since 2026-12-03 the windows only open after a deliberate reset at all (see
// setupApWindowsLeft), never after a PANIC/WDT reset, so that crash loop can't start any more -
// this file is now a second line of defence.
//
// It used to count every window ever opened, and was never zeroed except by the API flag (see
// DeviceConfig::resetSetupApAttempts) - so once a card had seen 3 windows, the AP never came back,
// not even after a deliberate power cycle. Now a deliberate reset - POWERON (battery connected,
// or the EN/RST button) or EXT - also zeroes it (see maybeRunSetupApWindow()): a person re-powering
// the unit wants the window, and the crash loop this guards against only ever produces PANIC/WDT
// resets, never those.
#define SETUP_AP_MAX_BOOT_COUNT  3
#define SETUP_AP_ATTEMPTS_FILE   "/setup_ap_attempts.txt"
#define SETUP_AP_NEXT_BOOT_DELAY_S 1   // See loop() - replaces the normal cameraIntervalS wait while
                                        // still inside the setup window's boot budget above, so the
                                        // next boot's setup window is available right away rather
                                        // than waiting out a full interval on top of the one that
                                        // just ran for minutes on its own
#define SETUP_AP_WINDOW_MS       (10UL * 60 * 1000)  // How long the hotspot stays up before continuing on to deep sleep
                                                      // (the installer can close it sooner - "/close")
// JPEG quality for the full-resolution capture (lower number = higher quality, bigger file).
// esp32-camera sizes its JPEG frame buffer at a fixed width*height/5 (960 KB at QSXGA), and a
// frame that doesn't fit is silently truncated and dropped - esp_camera_fb_get() just times out.
// At q=5 a bright, detailed daytime scene runs past that (largest seen getting through: 926 KB;
// esp32 2 failed every daytime capture 2026-12-04/05 while working all night). So capturePhoto()
// shoots at CAPTURE_JPEG_QUALITY first and, if that comes back empty, retries at
// CAPTURE_JPEG_QUALITY_FALLBACK - dark/plain scenes keep full quality, bright ones still get a frame.
#define CAPTURE_JPEG_QUALITY           5
#define CAPTURE_JPEG_QUALITY_FALLBACK  12
#define CAPTURE_FALLBACK_ATTEMPTS      2   // At the fallback quality - the first grab after the change can
                                           // still be a frame the sensor started encoding at the old quality
#define SETUP_AP_STREAM_FRAMESIZE       FRAMESIZE_SVGA  // Much lighter than the QSXGA capture - plenty to check framing/focus
#define SETUP_AP_STREAM_FRAME_INTERVAL_MS (300UL)      // Gap the page leaves between "/frame" requests - keeps the softAP link comfortable
#define SETUP_AP_SSID_PREFIX     "EnviroCam-"
#define SETUP_AP_PASSWORD        "envirocam"          // Shared across all units - keep it out of range of anyone but the install crew

// Off for now (2026-09-10) - BLE advertising in runSetupApWindow() has been the source of three
// separate field crashes in as many days ([[esp32-ble-adv-double-exception]],
// [[esp32-setup-ap-wifi-teardown-sys-evt]]), all landing on ESP-IDF's fixed 2KB sys_evt task stack,
// which a plain "framework = arduino" build can't resize. None of the fixes tried so far (moving
// NimBLE calls off that stack, cutting a redundant WiFi teardown call) have stopped it recurring.
// Rather than keep chasing individual crash signatures in a subsystem that isn't essential to the
// setup window actually working (the status/photo page and the AP itself are plain WiFi/WebServer,
// no BLE involved), turning BLE off entirely until the rest of the firmware (GPS backoff, cellular
// fallback, modem power-off) is confirmed stable in the field. An installer without BLE just needs
// to type the AP's SSID (still logged/shown same as always) instead of it being discovered
// automatically - a usability regression, not a functional one. Flip this back to 1 to re-enable;
// every BLE call site below is still intact, just compiled out.
#define SETUP_AP_ENABLE_BLE_ADVERTISING 0

// Defaults used until a config.json exists (i.e. before the API has ever handed back a
// Device row - see applyDeviceConfigFromApiResponse). Names match the Device model's JSON
// property names on the API side (System.Text.Json defaults to camelCase).
//
// daytimeStartsAtH/daytimeEndsAtH are *local* hours (see utcOffsetMinutes below) marking the
// working day - purely a fixed schedule for computeSleepSeconds()'s sleepDuringNight feature
// (activity/uploads are unlikely outside it), unrelated to actual sunlight. Long-exposure
// switching uses real sunrise/sunset instead - see isNightForExposure().
#define DEFAULT_SLEEP_DURING_NIGHT   false
#define DEFAULT_DAYTIME_STARTS_AT_H  7
#define DEFAULT_DAYTIME_ENDS_AT_H    17
#define DEFAULT_CAMERA_INTERVAL_S    60

// With sleepDuringNight enabled, computeSleepSeconds() would otherwise sleep straight through from
// daytimeEndsAtH to daytimeStartsAtH in one shot. Instead the unit wakes once an hour, on the
// local hour (22:00, 23:00, ...), to check in (telemetry/config/OTA - the capture still happens
// too). NIGHT_CHECKIN_MIN_SLEEP_S guards the one degenerate case: if a long wake cycle leaves us
// only moments before the next hour boundary, skip it and aim for the following hour rather than
// waking again almost immediately. daytimeStartsAtH is itself an hour boundary, so the last sleep
// of the night lands on it naturally.
#define NIGHT_CHECKIN_MIN_SLEEP_S    (5UL * 60)

// A night check-in wake is already online for telemetry/config/OTA (see nightCheckin in
// runWakeCycle()) and, with sleepDuringNight only capturing once an hour overnight instead of
// every cameraIntervalS, has far more slack than a daytime wake to spend on draining any upload
// backlog before the next capture is due. Multiplies the flat per-cycle batch caps in
// uploadPendingTelemetry()/uploadPendingImages() on those wakes only - daytime wakes, and the
// "5x expected" excessive-backlog threshold that keeps reconnecting every cycle until a genuinely
// oversized backlog is back to normal, are unaffected.
#define NIGHT_CHECKIN_UPLOAD_BATCH_MULTIPLIER 5

// Fixed local-time offset from UTC, in minutes, used only for interpreting
// daytimeStartsAtH/daytimeEndsAtH as wall-clock local time (see utcToLocalTm()/
// isOutsideWorkingHours()) - a real IANA timezone database isn't available on this hardware, and
// GMT_OFFSET_SEC/DAY_LIGHT_OFFSET_SEC above are deliberately left at 0 so every *other* timestamp
// in this firmware (logs, ISO8601 fields, isNightForExposure()'s sun math) stays in UTC. This is
// a plain fixed offset, not auto-adjusting daylight saving - NZDT (UTC+13) vs NZST (UTC+12)
// currently has to be toggled by hand via config.json/the API twice a year. Automating that is a
// reasonable future improvement if it becomes a hassle.
#define DEFAULT_UTC_OFFSET_MINUTES   (12 * 60)   // NZST, UTC+12
// Fallback location for isNightForExposure()'s sunrise/sunset calculation, used whenever
// deviceConfig.geoLat/geoLon are still their default 0,0 (no GPS fix yet - see
// updateGeoLocationIfDue()). Wellington, NZ - close enough for every unit currently deployed that
// a fix hasn't landed for yet; a device with a real fix always uses that instead.
#define DEFAULT_LAT (-41.2887)
#define DEFAULT_LON (174.7771)

// Stretches the capture interval out as the battery gets low, to conserve what's left - see
// applyLowBatteryIntervalFloor(). Each is a floor, not an override: it only ever lengthens
// whatever cameraIntervalS is already configured, never shortens it.
#define BATTERY_LOW_PERCENT_50       50
#define BATTERY_LOW_PERCENT_25       25
#define BATTERY_LOW_PERCENT_15       15
#define BATTERY_LOW_INTERVAL_50_S    (5 * 60)     // 5 minutes
#define BATTERY_LOW_INTERVAL_25_S    (15 * 60)    // 15 minutes
#define BATTERY_LOW_INTERVAL_15_S    (60 * 60)    // 1 hour

// Gentler floors for configCheckIntervalS - see applyLowBatteryConfigCheckFloor(). A config
// check is one small GET, so it keeps its configured cadence until 25%, and is only stretched
// modestly below that, so config changes (support mode off, longer interval) still reach a
// flagging unit reasonably quickly. No 50% tier on purpose.
#define BATTERY_LOW_CONFIG_CHECK_25_S  (5 * 60)    // 5 minutes
#define BATTERY_LOW_CONFIG_CHECK_15_S  (15 * 60)   // 15 minutes

#define DEFAULT_API_URL              "https://timelapse-dev.azurewebsites.net/api/"
#define DEFAULT_HFLIP                false
#define DEFAULT_VFLIP                false
#define DEFAULT_GEO_INTERVAL_S       0           // 0 = never power the GPS up for routine position checks (see updateGeoLocationIfDue()) - set the position from the setup AP page instead
#define DEFAULT_AUTO_SYNC_PERIOD_S   (5 * 60)    // Force a WiFi resync/upload after this long, to correct clock drift
#define DEFAULT_CAMERA_MODEL         "OV5640"    // Overridden below by on-the-fly PID detection - see setup()
#define DEFAULT_CAMERA_WARMUP_FRAMES 2            // Frames grabbed+discarded after sensor init to let AEC/AWB converge - see setup()
#define DEFAULT_SUPPORT_MODE         false        // See loop() - true keeps the board awake instead of deep-sleeping

// Mirrors the Raspberry Pi units' camera.enable_long_exposure_at_night (see scripts/savePhotos.py)
// as closely as the OV5640 hardware allows - see setupCameraNightExposure(). Off by default: this
// is a much rougher lever than the Pi's libcamera ExposureTime control (see that function's
// comment), and wants field verification on real hardware before being turned on fleet-wide.
#define DEFAULT_ENABLE_LONG_EXPOSURE_AT_NIGHT true
// esp_camera's OV5640 driver derives the sensor's whole PLL/pixel-clock chain from
// camera_config_t.xclk_freq_hz (see set_framesize() in the esp32-camera component) - halving
// xclk roughly halves pixel clock, which roughly doubles how long the sensor's fixed per-frame
// exposure-line ceiling is worth in wall-clock time. 8MHz (vs. the normal 20MHz - see
// config.xclk_freq_hz below) lands comfortably inside the OV5640's documented PLL input/VCO
// range while giving roughly a 2.5x longer max exposure than the daytime clock allows. Tunable
// via config.json without a reflash if a deployed unit needs a different value.
#define DEFAULT_LONG_EXPOSURE_XCLK_HZ (8000000UL)
// set_aec_value() (see ov5640.c) clamps whatever's passed to the sensor's *current* total frame
// length in lines (register 0x380e/0x380f, "VTS") - but pinning exposure to that literal ceiling
// leaves the sensor zero blanking/readout margin, which is out of spec (most OV-series sensors
// need exposure lines <= VTS - 4) and was observed causing roughly a coin-flip's worth of failed/
// corrupted captures ("Capturing camera failed!") - see setupCameraNightExposure(). Backed off a
// bit further than the datasheet's bare minimum since this hasn't been characterised on real
// hardware yet.
#define NIGHT_EXPOSURE_MARGIN_LINES 16

// utilities.h defines MODEM_GPS_ENABLE_GPIO/MODEM_GPS_ENABLE_LEVEL etc. per board, but not this -
// matches LilyGo's own reference examples for the SIM7670G-S3 (e.g. LilyGo-Modem-Series/examples/Traccar).
#define MODEM_POWERON_PULSE_WIDTH_MS 100

// SIM7672X Series Hardware Design (SIMCom, s3.2.2/Table 13): forcing the module off by holding
// PWRKEY low needs >= 2.5s (Toff), a completely different pulse width to the ~100ms power-ON
// pulse above. Used by modemPowerOff() as the fallback when the modem never answered AT this
// cycle, since that path can't reach it with AT+CPOF. A little margin over the 2.5s minimum.
#define MODEM_POWEROFF_PULSE_WIDTH_MS 2600

#define GEO_MODEM_BOOT_RETRIES       30      // testAT() attempts before re-pulsing PWRKEY
#define GEO_FIX_TIMEOUT_MS           120000  // Give up on a GPS fix after this long, this cycle

// A unit with no sky visibility (or a modem that's stopped answering AT) will otherwise burn a
// full GEO_FIX_TIMEOUT_MS - plus a modem power-on - every single time GPS is due, forever. After
// GPS_FAILURE_BACKOFF_THRESHOLD consecutive failures, skip the next GPS_FAILURE_BACKOFF_SKIPS due
// checks outright (see updateGeoLocationIfDue()) before trying again - counted in attempts rather
// than wall-clock time so it scales with geoIntervalS instead of needing its own clock.
#define GPS_FAILURE_BACKOFF_THRESHOLD 3
#define GPS_FAILURE_BACKOFF_SKIPS     10

// Same idea for gpsSyncTime() - the no-WiFi/no-cellular/no-clock last resort - but counted
// separately from the location backoff above: a unit that's backed off from routine position
// fixes still needs to be able to try to recover its clock. Skips are counted in wake cycles.
#define GPS_CLOCK_FAILURE_BACKOFF_THRESHOLD 3
#define GPS_CLOCK_FAILURE_BACKOFF_SKIPS     5
// Any clock earlier than this is treated as "never set" (a fresh power-on starts at 1970), same
// 2024 floor cellularSyncTime() uses to reject implausible network time. 2024-01-01T00:00:00Z.
#define CLOCK_PLAUSIBLE_AFTER_EPOCH  1704067200
// ...and anything from here on as garbage rather than a set clock - 2036-01-01T00:00:00Z, safely
// short of 32-bit time_t's 2038 wrap. See sanitizeClockAtBoot().
#define CLOCK_PLAUSIBLE_BEFORE_EPOCH 2082758400
// A clock reading further than this past the last successful sync is also treated as garbage.
#define CLOCK_MAX_AHEAD_OF_LAST_SYNC_S (400L * 86400L)
// After a reset, so is one earlier than the last successful sync by more than this.
#define CLOCK_MAX_BEHIND_LAST_SYNC_S   (5L * 60L)

// Fastest-first AT+IPR values to try for the modem's own AT/data UART - see negotiateModemBaud().
// 600-460800 is the *complete* <speed> range AT+IPR's write command accepts (SIM767XX Series AT
// Command Manual V1.01 s8.2.3) - there is no value anywhere near the SIM7670G's separately quoted
// "5Mbps" spec, because that number is the LTE Cat-1bis radio's over-the-air uplink rate to the
// tower, not this local wire between the ESP32 and the modem chip. 460800 (4x MODEM_BAUDRATE) is
// the actual ceiling available here. MODEM_BAUDRATE itself is deliberately not in this list -
// negotiateModemBaud() already falls back to it as the guaranteed-working rate once modemPowerOn()
// has confirmed the modem answers AT there.
static const uint32_t MODEM_FAST_BAUDRATES[] = {460800, 230400};

// IR night kit (IR-cut filter + IR LEDs - see ir_driver.h and ir-driver-stripboard.md). Detected on
// the I2C bus each boot; everything about it is skipped on a unit without the board.
//
// DeviceConfig::irMode: "auto" lights the LEDs and moves the filter aside once the sun is below
// IR_NIGHT_SUN_ALTITUDE_DEG; "off" never does; "night" always does (for testing in daylight).
#define DEFAULT_IR_MODE            "auto"
// End of civil twilight, not sunset (which is when long exposure starts): there's still plenty of
// light for a colour photo in between, and a lit photo is always greyscale.
#define IR_NIGHT_SUN_ALTITUDE_DEG  (-6.0)
// Frames discarded before a lit photo, if cameraWarmupFrames is lower. The driver's two buffers
// (fb_count) can both hold frames from before the LEDs came on or the exposure was settled.
#define IR_MIN_WARMUP_FRAMES       3
// Lit photos (OV5640 only) are metered by the firmware - see meterIrExposure(). These are the limits
// it works within, both in config.json; it only goes near them when the scene is dark enough.
// Exposure is a multiple of the normal night exposure, limited to what fits in the driver's 4 s
// frame timeout, bearing in mind a grab can wait for most of one frame before getting the next.
#define DEFAULT_IR_EXPOSURE_MULTIPLIER 3
#define MAX_IR_EXPOSURE_MULTIPLIER     4
#define DEFAULT_IR_MAX_GAIN            64    // The sensor's maximum
#define IR_METER_MAX_STEPS             6
// Time per sensor line at 8 MHz xclk, measured from frame times on hardware (1506 ms / 5904 lines).
#define IR_LINE_MS_AT_8MHZ             0.255f
// High gain means noise, and noise compresses badly: with the filter blocking IR, frames at 20x gain
// and up overflowed the driver's 960 KB buffer at quality 10, each costing a 4 s timeout with the
// LEDs on. Properly lit ones have plenty of room: 180-220 KB at quality 10 and up to 8x gain, 170 KB
// at quality 24 and 12x (2026-12-27).
#define IR_JPEG_QUALITY                5     // up to IR_LOW_NOISE_GAIN
#define IR_JPEG_QUALITY_MEDIUM         10    // up to IR_MEDIUM_NOISE_GAIN
#define IR_MEDIUM_NOISE_GAIN           16.0f
#define IR_JPEG_QUALITY_NOISY          24    // above it
#define IR_JPEG_QUALITY_FALLBACK       20    // if that overflows anyway...
#define IR_JPEG_QUALITY_FALLBACK_NOISY 40    // ...and for IR_JPEG_QUALITY_NOISY
// checkIrLightPath(): fixed gain, and how long to wait after each change - over three frames at the
// ~0.55 s a normal night frame takes.
#define IR_CHECK_GAIN                  16
#define IR_CHECK_SETTLE_MS             2000
#define IR_CHECK_CLEAR_DIFFERENCE      20    // brightness (0-255) the LEDs must add before a reversed filter is corrected

IrDriver irDriver;
// Where the filter was last put. It latches, so it stays there through deep sleep, and only needs
// moving on a change. RTC memory: any other reset makes it Unknown, and the next photo moves it.
RTC_DATA_ATTR IrFilter irFilterPosition = IrFilter::Unknown;
// The sensor's normal frame length (lines) while meterIrExposure() is in charge of it, else 0.
int irNormalFrameLines = 0;
int irJpegQuality = IR_JPEG_QUALITY;   // chosen by meterIrExposure() for the current lit photo
uint32_t irLitAtMs = 0;                // when the LEDs came on for the current lit photo
// Exposure lines x gain the last lit photo settled on, where the next one starts metering. 0 = none yet.
RTC_DATA_ATTR float irLastLight = 0;
// checkIrLightPath() has run since the last reset (deep sleep aside).
RTC_DATA_ATTR bool irLightPathChecked = false;
// Its result, for the setup page and the website - see irStatusText().
RTC_DATA_ATTR char irLastCheck[128] = "";

RTC_DATA_ATTR int bootCount = 0;
// Setup-AP windows still to open in this power cycle - see armSetupApWindows(). RTC memory, so it
// survives deep sleep but is re-initialised (to 0) by any other reset.
RTC_DATA_ATTR uint8_t setupApWindowsLeft = 0;

// Remote setup-AP request from the website - see Device.SetupApRequestId in timelapse.core, and
// maybeRunSetupApWindow(). Picked up from any config response; the window opens at the top of
// the next wake (loop() sleeps only SETUP_AP_NEXT_BOOT_DELAY_S while one is pending), since it has
// to run before that wake's uplink comes up.
// - setupApRequestPending: the server's request id still to open a window for, 0 = none.
// - setupApRequestFinished: the last request a window was opened (or skipped) for - marked before
//   the window opens, so a crash inside it can't re-open it, and so a response still showing it
//   outstanding (before the acknowledgement below lands) doesn't re-arm it.
// - setupApAckPending/setupApAckOpened: the request to acknowledge, and whether its window
//   actually opened - sent on the next config check (see checkConfigOnly()), which this forces.
// RTC memory: a power-on forgets all this, but a power-on arms the normal setup windows anyway.
RTC_DATA_ATTR uint32_t setupApRequestPending = 0;
RTC_DATA_ATTR uint32_t setupApRequestFinished = 0;
RTC_DATA_ATTR uint32_t setupApAckPending = 0;
RTC_DATA_ATTR bool setupApAckOpened = false;

// See CLOCK_SESSION_FILE - set by updateClockSession() at the top of every runWakeCycle(), only
// meaningful while the clock is unsynced (it picks the UNSYNCED_CAMERA_DIR subdirectory).
uint32_t clockSessionId = 0;

// Raw clock reading taken at the start of each runWakeCycle(), before any sync attempt - see
// onClockSyncedThisWake(). wakeClockAnchorMs is gettimeofday() in ms, wakeMillisAnchor is
// millis() at the same instant, so the raw clock "now" can still be worked out after a sync has
// overwritten it: wakeClockAnchorMs + (millis() - wakeMillisAnchor).
int64_t wakeClockAnchorMs = 0;
uint32_t wakeMillisAnchor = 0;
bool wakeClockUnsynced = false;

// For noteClockSetFromSource()'s drift logging. wakeClockWasSet is whether the clock was already
// plausible when this wake started (unlike wakeClockUnsynced, onClockSyncedThisWake() doesn't
// clear it); clockDriftLoggedThisWake stops a second set in the same wake from being measured
// against an anchor the first one already made stale. lastClockSetRealMs is the real time of the
// last set from an outside source, to turn an offset into a rate - RTC memory, so it survives
// deep sleep; if a power loss or panic wipes it, the next set just logs the offset without a rate.
bool wakeClockWasSet = false;
bool clockDriftLoggedThisWake = false;
RTC_DATA_ATTR int64_t lastClockSetRealMs = 0;

// Consecutive GPS-fix failure count and remaining backoff skips - see GPS_FAILURE_BACKOFF_THRESHOLD
// above. RTC memory rather than CONFIG_FILE: only needs to survive deep sleep between wake cycles,
// not a real power loss, and a device that's just power-cycled deserves a fresh attempt anyway.
RTC_DATA_ATTR int gpsConsecutiveFailures = 0;

// Cellular connect backoff - see CELLULAR_BACKOFF_THRESHOLD. RTC memory, so a power cycle (e.g.
// after putting a SIM back in) clears it and the next wake tries straight away.
RTC_DATA_ATTR int cellConsecutiveFailures = 0;
RTC_DATA_ATTR time_t cellRetryNotBeforeUtc = 0;

// The scheduled time (time(nullptr) epoch) of the last capture - see captureDueNow(). Kept on a
// cameraIntervalS grid where possible rather than "when the shot actually happened", so photos
// don't creep later by each wake's boot time. RTC memory: a power-on loses it, which just means
// the first wake after takes a photo straight away. 0 = no capture yet this power-up.
RTC_DATA_ATTR time_t lastCaptureSlotUtc = 0;

// When config last arrived from the API (any response carrying the device - see
// applyDeviceConfigFromApiResponse()), for configCheckDue(). RTC memory: lost on power-on,
// which just makes the first wake after check straight away.
RTC_DATA_ATTR time_t lastConfigCheckUtc = 0;

// Ad-hoc capture: a one-off "photo + telemetry upload now" request from the website - see
// Device.AdhocCaptureRequestId in timelapse.core. Picked up from any config response (see
// applyDeviceConfigFromApiResponse()), so a config-check wake acts on it straight away; one
// picked up from a sync's responses is acted on next wake (adhocRequestPending forces a sync).
// - adhocRequestPending: the server's request id still to do here, 0 = none.
// - adhocCapturedFor: the request the photo now waiting in the backlog was taken for, so a wake
//   whose upload failed retries the upload without taking another photo.
// - adhocRequestFinished: the last request done (its photo uploaded) or given up on (see
//   ADHOC_MAX_CAPTURE_ATTEMPTS), so a response still showing it outstanding doesn't re-arm it.
// RTC memory: a power-on forgets all this - at worst one extra photo for a request the server
// still shows outstanding.
#define ADHOC_MAX_CAPTURE_ATTEMPTS 3
RTC_DATA_ATTR uint32_t adhocRequestPending = 0;
RTC_DATA_ATTR uint32_t adhocCapturedFor = 0;
RTC_DATA_ATTR uint32_t adhocRequestFinished = 0;
RTC_DATA_ATTR uint8_t adhocCaptureAttempts = 0;

RTC_DATA_ATTR int gpsBackoffSkipsRemaining = 0;
RTC_DATA_ATTR int gpsClockConsecutiveFailures = 0;
RTC_DATA_ATTR int gpsClockBackoffSkipsRemaining = 0;

struct TelemetryCounts {
    int pendingImages;
    int pendingTelemetry;
};

// Config handed back by the API in the Device object nested in every Image/Telemetry POST
// response (see applyDeviceConfigFromApiResponse), and cached to CONFIG_FILE. Reloaded fresh
// from SD every boot (deep sleep doesn't preserve normal RAM).
struct DeviceConfig {
    bool sleepDuringNight = DEFAULT_SLEEP_DURING_NIGHT;
    int daytimeStartsAtH = DEFAULT_DAYTIME_STARTS_AT_H;
    int daytimeEndsAtH = DEFAULT_DAYTIME_ENDS_AT_H;
    // See DEFAULT_UTC_OFFSET_MINUTES above - only affects daytimeStartsAtH/daytimeEndsAtH.
    int utcOffsetMinutes = DEFAULT_UTC_OFFSET_MINUTES;
    uint32_t cameraIntervalS = DEFAULT_CAMERA_INTERVAL_S;
    String apiUrl = DEFAULT_API_URL;
    bool hflip = DEFAULT_HFLIP;
    bool vflip = DEFAULT_VFLIP;
    uint32_t autoSyncPeriodS = DEFAULT_AUTO_SYNC_PERIOD_S;

    // How often to just ask the API for this device's config (GET api/Devices/Config) between
    // full syncs - so a short value (e.g. 60 s) gets config changes onto the device quickly
    // without pushing telemetry/images/logs every time. 0 = off (config only arrives with a full
    // sync, as before). See configCheckDue() / runWakeCycle().
    uint32_t configCheckIntervalS = 0;

    // APN for the cellular fallback uplink. Empty means "use the compiled-in CELLULAR_APN from
    // secrets.cpp" - see effectiveApn(). Only consulted when WiFi association fails and the modem
    // data path is brought up (see cellularConnect()).
    String apn = "";

    // Set remotely (see the API's Device row / scripts/uploadPending.py's identical field for the
    // Raspberry Pi units) to keep the board awake indefinitely instead of deep-sleeping between
    // wake cycles - see loop(). Meant for a technician who needs the board reliably reachable
    // (serial/OTA) rather than asleep most of the time.
    bool supportMode = DEFAULT_SUPPORT_MODE;

    // Set remotely via the API - a one-shot trigger (see SETUP_AP_ATTEMPTS_FILE's comment above)
    // that clears that SD-tracked crashed-window count. Mostly redundant now that a deliberate
    // power cycle clears it too (the window only ever opens on a power cycle's first few boots
    // anyway), but kept since the API side still has the field. Consumed and cleared back to false the next boot that sees it set (see setup()) - the
    // API side is free to leave its own copy true indefinitely, it only has to go false and back
    // to true again to fire a second time.
    bool resetSetupApAttempts = false;

    // See DEFAULT_ENABLE_LONG_EXPOSURE_AT_NIGHT/DEFAULT_LONG_EXPOSURE_XCLK_HZ above and
    // setupCameraNightExposure() below - OV5640 only, silently ignored on OV2640 (its driver has
    // no equivalent lever - see setupCameraNightExposure()'s comment).
    bool enableLongExposureAtNight = DEFAULT_ENABLE_LONG_EXPOSURE_AT_NIGHT;
    uint32_t longExposureXclkHz = DEFAULT_LONG_EXPOSURE_XCLK_HZ;
    String irMode = DEFAULT_IR_MODE;   // "auto" / "off" / "night" - see DEFAULT_IR_MODE
    // Which way round the filter coil is wired: "auto" (worked out by checkIrLightPath(), and changeable
    // on the setup page), or "normal"/"reversed" to fix it from the website - see applyIrFilterDirection().
    String irFilterDirection = "auto";
    bool irColour = false;   // leave IR photos in (false) colour instead of greyscale
    uint8_t irExposureMultiplier = DEFAULT_IR_EXPOSURE_MULTIPLIER;   // 1 to MAX_IR_EXPOSURE_MULTIPLIER
    uint8_t irMaxGain = DEFAULT_IR_MAX_GAIN;                         // 1 to 64

    // What sensor is actually fitted - "OV5640" or "OV2640". Set from on-the-fly PID detection
    // every boot (see setup()), which is authoritative whenever it recognises the sensor; this
    // field only actually gets *used* to pick a target resolution if detection comes back with
    // something unrecognised (e.g. a driver update adding new PIDs). Still persisted to
    // CONFIG_FILE / handed back to the API each boot so it shows up centrally without needing a
    // fresh detection pass to find out what's on a given device.
    String cameraModel = DEFAULT_CAMERA_MODEL;

    // How many frames to grab and throw away right after sensor init before keeping one - the
    // sensor's auto-exposure/auto-white-balance haven't converged yet on the first frame or two
    // after power-on, which otherwise shows up as inconsistent exposure/colour cast between
    // captures (each cycle powers the camera off - see setCameraPower(false) - so this isn't a
    // one-time startup cost, it happens every single wake).
    uint8_t cameraWarmupFrames = DEFAULT_CAMERA_WARMUP_FRAMES;

    // Locally-determined (see updateGeoLocationIfDue()) - never handed back by the API, unlike
    // everything above, so applyConfigFields() only ever touches these when reading CONFIG_FILE
    // back, never from an API response. Kept here (rather than only in RAM) so a device that's
    // deep-sleeping most of the time still has a last-known position to work from - e.g. for
    // sunrise/sunset - without needing a fresh fix on every single boot.
    uint32_t geoIntervalS = DEFAULT_GEO_INTERVAL_S;
    double geoLat = 0;
    double geoLon = 0;
    String geoTimeRecorded = "";   // ISO8601 - empty means never recorded

    // Which uplinks runWakeCycle() may try - set from the setup AP page only (see the "/uplinks"
    // handler), and like the geo* fields never taken from an API response: readDeviceConfig()
    // applies them from CONFIG_FILE itself rather than via applyConfigFields(), so a bad server
    // value can't switch off the very link that would be needed to switch it back on. Both off is
    // allowed (the page warns) - the unit then captures offline until someone re-enables one.
    // cellularEnabled has no effect on a CELLULAR_UPLINK_ENABLED=0 build (cellular is never tried).
    bool wifiEnabled = true;
    bool cellularEnabled = true;
};

DeviceConfig deviceConfig;

// Set in setup() - true on the boots that may open the setup AP window (see
// SETUP_AP_MAX_BOOT_COUNT). Consumed by the first runWakeCycle() of the boot (see
// maybeRunSetupApWindow()), so support mode's repeat runWakeCycle() calls never reopen it.
bool setupApEligibleThisBoot = false;

// Set by capturePhoto() to that capture's own timestamp + cameraIntervalS - anchored to when the
// last shot actually happened rather than a fixed wall-clock grid, so support mode's repeated
// wake cycles land captures as close to cameraIntervalS apart as the upload/GPS/connect work in
// between allows (see captureIfDueDuringUpload() and loop()'s support-mode delay). Not persisted -
// a real deep sleep only ever happens outside support mode, where nothing consults this anyway.
uint32_t nextCaptureDueMs = 0;

// The SIM7670G's cellular/GNSS modem, talked to over the UART wired up as SerialAT (see
// utilities.h) - used for GPS (see updateGeoLocationIfDue()) and, when WiFi is unavailable, for
// the LTE data + TLS uplink (see cellularConnect() / connectApiClient()).
TinyGsm modem(SerialAT);

// Which path (if any) this wake cycle reached the API over. Set in runWakeCycle() - WiFi is tried
// first, cellular only if WiFi association fails. uploadPendingTelemetry()/uploadPendingImages()
// and connectApiClient() branch on this. Reset to UPLINK_NONE implicitly every boot (deep sleep
// clears RAM).
enum UplinkKind { UPLINK_NONE, UPLINK_WIFI, UPLINK_CELL };
UplinkKind g_uplink = UPLINK_NONE;

// True between modemPowerOn() and modemPowerOff(). The modem is a separate chip with its own
// power domain, so it has to be explicitly powered down (AT+CPOF) before deep sleep or it keeps
// draining the battery. modemPowerOn() is idempotent so GPS and the cellular uplink can both ask
// for it in the same cycle without a double power-on pulse.
bool g_modemPoweredOn = false;

// True as soon as PWRKEY has been pulsed this wake cycle, even if the modem never answered AT
// (g_modemPoweredOn stays false in that case). modemPowerOff() needs this - not g_modemPoweredOn -
// to decide whether it has anything to power down: a modem that never came up is still drawing
// current from VBAT and has to be forced off via a hardware PWRKEY hold, since it can't be reached
// with AT+CPOF (see modemPowerOff()).
bool g_modemPowerOnAttempted = false;

// The UART rate SerialAT is currently running at (see negotiateModemBaud()), and when it was last
// switched - so modemDiagnoseSilence() can tell a modem that has reset back to its MODEM_BAUDRATE
// boot default apart from one that's genuinely hung.
uint32_t g_modemBaud = MODEM_BAUDRATE;
uint32_t g_modemBaudSwitchedAtMs = 0;

// modemDiagnoseSilence()'s reboot watch (and the probe it can trigger) costs 30-75 s, so it runs
// at most once per wake cycle. Cleared in modemPowerOff() - support mode re-runs the cycle without
// a reboot.
bool g_modemRebootWatchDone = false;

// Whether the modem's ATI (model, firmware revision, IMEI) has been logged since the last
// power-on/reset - see logModemIdentityOnce(). RTC memory, so it's logged once per power cycle,
// not every wake.
RTC_DATA_ATTR bool g_modemIdentityLogged = false;

// Whether modemRebootLoopProbe() has run since the last power-on/reset. A looping modem gives the
// same answers every time and the probe costs up to ~1.5 min, so a board stuck in the loop pays it
// once per power cycle rather than on every cellular retry. The 30 s reboot watch still runs once
// per wake. RTC memory, like g_modemIdentityLogged.
RTC_DATA_ATTR bool g_modemRebootProbeDone = false;

// How long modemCpofVerified()'s last AT+CPOF took to be acknowledged, and then for the modem to
// stop answering - reported (and cleared) by runWakeCycle()'s teardown timing line.
uint32_t g_modemCpofAckMs = 0;
uint32_t g_modemCpofSilentMs = 0;

// Defined further down (grouped with updateGeoLocationIfDue(), since they share the modem) but
// referenced earlier by connectApiClient() / the upload functions / runWakeCycle().
String effectiveApn(const DeviceConfig &config);
bool uplinkConnected();
bool modemPowerOn();
void modemPowerOff();
bool cellularConnect(const DeviceConfig &config);
bool cellularSyncTime();
bool gpsSyncTime(DeviceConfig &config);

// Piecewise-linear state-of-charge curve for a single-cell 3.7V Li-ion (these boards run off a
// single 3400mAh cell). Mirrors VoltageToPercentageHelper.cs on the API side, so a percentage
// computed here lines up with one the API would compute from raw voltage.
struct VoltagePercentPoint {
    uint16_t mv;
    uint8_t percent;
};

const VoltagePercentPoint BATTERY_CURVE[] = {
    {4200, 100},
    {3880, 90},
    {3750, 80},
    {3650, 70},
    {3535, 60},
    {3475, 50},
    {3435, 40},
    {3385, 30},
    {3280, 20},
    {3000, 10},
    {2800, 0},
};
const size_t BATTERY_CURVE_LAST = sizeof(BATTERY_CURVE) / sizeof(BATTERY_CURVE[0]) - 1;

// Struct definitions used in function signatures below are kept up here, ahead of every
// function that uses them - the Arduino IDE auto-generates forward declarations for every
// function and inserts them near the top of the file, ahead of code that (in source order)
// comes later. A struct defined further down than the functions using it would otherwise be
// unknown to the compiler at the point that auto-generated declaration lands ("'Foo' does not
// name a type"). DeviceConfig above is fine because it's already up here for the same reason.

// Where telemetry/images get filed under TELEMETRY_DIR/CAMERA_DIR - bucketed by
// yyyy/mm/dd/hh so no single directory ever accumulates more than a handful of entries no
// matter how large the backlog grows (a flat directory gets linearly slower to scan *and* to
// create new files in, on FAT, as it fills up - this is what was causing the slowdown).
// The leaf name carries the full yyyymmdd-hhmmss (not just mmss) so a file is still
// unambiguous if it ever ends up copied out of its yyyy/mm/dd/hh bucket - e.g. into a flat
// backup folder - and so two captures inside the same minute don't collide (the capture
// interval has been as low as 10s in the past).
// Images also carry a "-<sequence>" suffix (see IMAGE_SEQ_FILE), e.g. "20260813-140530-000123".
// If the clock was never synced, the raw clock value is used as-is (e.g. 1970-01-01 plus however
// long since power-on) under a "session-NNNN/" prefix and synced = false - see getDatedPath().
struct DatedPath {
    String dirPath;    // e.g. "2026/08/13/14", or "session-0005/1970/01/01/00" when !synced
    String leafName;   // e.g. "20260813-140530-000123"
    bool synced;
};

// Pieces of a parsed apiUrl (e.g. "https://timelapse-dev.azurewebsites.net/api/") - what
// WiFiClient(Secure)::connect() and the manually-built HTTP request need.
struct ParsedUrl {
    bool https;
    String host;
    uint16_t port;
    String path;   // includes leading '/', excludes the endpoint name (e.g. "Image")
};

// One name/value pair of a multipart/form-data POST.
struct HttpFormField {
    String name;
    String value;
};

// Holds a connection to the API host that can be reused across several postMultipartForm() calls
// within one upload batch (see uploadPendingTelemetry()/uploadPendingImages()) instead of paying
// for a fresh TCP+TLS handshake - several seconds each on this hardware - on every single record.
// One instance is scoped to a single upload batch (a local in each of those functions), not kept
// across wake cycles.
struct ApiConnection {
    WiFiClientSecure secureClient;   // used when g_uplink == UPLINK_WIFI
    WiFiClient plainClient;          // ditto (http only - not used in practice, API is https)
    TinyGsmClientSecure gsmClient;   // used when g_uplink == UPLINK_CELL - modem-side TLS via AT+CCH*
    bool gsmClientInited = false;    // gsmClient.init() is deferred to first cellular use
    String host;
    uint16_t port = 0;
    bool https = false;
    bool isOpen = false;
};

// The one API connection for the whole wake - telemetry, images, core dumps, logs and the config
// check all go over it, so a full sync pays one TCP+TLS handshake (~4-5 s on LTE) instead of one
// per upload type, as it did when each function kept its own. Global rather than on the stack -
// gsmClient carries a ~2 KB RX FIFO. Closed once at the end of runWakeCycle(), before the modem
// is torn down (closing a cellular client needs the modem still answering AT).
ApiConnection g_apiConn;

// The API's Device.NetworkConfigRevision, as last seen in a config response this wake (-1 = not
// seen: no response yet, or an API too old to have it) - see syncNetworkConfig().
long g_serverNetworkRevision = -1;

// ---- Over-the-air firmware update (see otaUpdateIfDue()) ----
// The update target from this wake's config response (Device.TargetFirmware* on the API). RAM
// only: every full sync gets a fresh copy with its telemetry response.
struct OtaTarget {
    bool seen = false;          // a config response this wake carried the fields
    long id = 0;
    String version;             // empty = no update wanted
    uint32_t size = 0;
    String sha256;              // lowercase hex
    bool allowOverCellular = true;
};
OtaTarget g_otaTarget;
// This boot is a freshly-installed image's trial run (ESP_OTA_IMG_PENDING_VERIFY) - see
// otaCheckBootState(). Forces a sync, and is cleared once the API has been reached.
bool g_otaTrial = false;
// A new image has been written and set as the boot partition - loop() restarts into it instead of
// deep-sleeping.
bool g_otaRebootPending = false;
// Backoff after a failed download/install, so a broken download isn't retried every sync. RTC, so a
// power cycle (or the restart after a successful update) clears it.
RTC_DATA_ATTR int otaConsecutiveFailures = 0;
RTC_DATA_ATTR time_t otaRetryNotBeforeUtc = 0;
void otaConfirmTrialIfPending();

// Guards the file-write half of logLine()/logf() - false until setupSD() confirms the card is
// mounted and LOG_DIR exists. Serial output happens either way, so nothing is lost before then.
bool sdReady = false;

// Use instead of Arduino's getLocalTime(&tm, 0). With a 0 ms timeout that function is racy: it
// takes start = millis() and then loops while (millis() - start) <= 0, so if the millisecond ticks
// over between those two reads the loop body never runs and it returns false even though the
// clock is set. Seen in the field as log lines stamped "unsynced" in the middle of a synced
// cellular session (busy UART/TLS traffic makes the tick more likely) - and the same false
// "clock not set" also hit computeSleepSeconds() (skipping night sleep), the night check-in
// decision and log rotation. Same check as getLocalTime() (year after 2016), with no loop.
bool localTimeIfSynced(struct tm *info)
{
    time_t now = time(nullptr);
    localtime_r(&now, info);
    return info->tm_year > (2016 - 1900);
}

// Prints `line` to Serial and, once the SD card is ready, appends it to LOG_FILE prefixed with
// the current date/time - lets a field unit's whole history be pulled off the SD card and
// grepped by date without ever needing a serial connection to it. See rotateLogIfNeeded() for
// the once-a-day file rollover, and logf() below for a printf-style version of this.
void logLine(const String &line)
{
    Serial.println(line);

    if (!sdReady) {
        return;
    }

    char timestamp[20] = "unsynced";
    struct tm timeinfo;
    if (localTimeIfSynced(&timeinfo)) {
        strftime(timestamp, sizeof(timestamp), "%Y-%m-%d %H:%M:%S", &timeinfo);
    }

    File file = SD.open(LOG_FILE, FILE_APPEND);
    if (!file) {
        Serial.println("Failed to open " LOG_FILE " for writing");
        return;
    }
    file.println(String(timestamp) + " " + line);
    file.close();
}

// printf-style version of logLine() - sized to fit the formatted message rather than truncated
// at some fixed stack buffer, since a few callers (e.g. full API response bodies) can run well
// past 1KB.
void logf(const char *format, ...)
{
    va_list args;
    va_start(args, format);
    va_list argsCopy;
    va_copy(argsCopy, args);
    int needed = vsnprintf(nullptr, 0, format, argsCopy);
    va_end(argsCopy);

    if (needed < 0) {
        va_end(args);
        return;
    }

    std::vector<char> buf(needed + 1);
    vsnprintf(buf.data(), buf.size(), format, args);
    va_end(args);

    logLine(String(buf.data()));
}

// Registered via esp_log_set_vprintf() in setup() - catches ESP-IDF's own ESP_LOGW/ESP_LOGE output
// (e.g. the esp32-camera driver's "Failed to get frame: timeout", or its DMA buffer malloc-failed
// message) and appends it to LOG_FILE alongside logLine()/logf(), not just Serial. Without this,
// a "Capturing camera failed!" entry never says *why* esp_camera_fb_get() returned NULL - the
// driver already logs the reason, it just never reached the SD card. esp_log_level_set("*", ...)
// in setup() keeps this to warnings/errors only, so routine INFO/DEBUG chatter from WiFi/BLE/the
// modem library doesn't turn into a flood of SD file opens every boot.
int fileLogVprintf(const char *fmt, va_list args)
{
    va_list argsCopy;
    va_copy(argsCopy, args);
    int written = vprintf(fmt, args);   // preserve the normal Serial/UART output

    if (sdReady) {
        char buf[256];
        vsnprintf(buf, sizeof(buf), fmt, argsCopy);

        char timestamp[20] = "unsynced";
        struct tm timeinfo;
        if (localTimeIfSynced(&timeinfo)) {
            strftime(timestamp, sizeof(timestamp), "%Y-%m-%d %H:%M:%S", &timeinfo);
        }

        File file = SD.open(LOG_FILE, FILE_APPEND);
        if (file) {
            file.print(String(timestamp) + " ");
            file.print(buf);   // ESP-IDF log lines already end in \r\n
            file.close();
        }
    }
    va_end(argsCopy);
    return written;
}

// esp_reset_reason() is the ROM/bootloader's own record of why this boot happened, surviving even
// resets that lose RTC memory (see bootCount) - unlike fileLogVprintf()/the PSRAM logging near
// esp_camera_fb_get(), which only explain a *clean* boot's failed capture, this is what tells us
// whether a run of low/resetting bootCount values (RTC_DATA_ATTR wiped) is a brownout, a watchdog
// timeout, a panic, or the unit genuinely losing power - none of which leave any other trace,
// since a brownout/panic reset happens before any app code (including our log hooks) runs.
const char *resetReasonName(esp_reset_reason_t reason)
{
    switch (reason) {
    case ESP_RST_POWERON:   return "POWERON (fresh power-on, or RTC memory lost)";
    case ESP_RST_BROWNOUT:  return "BROWNOUT (supply voltage dropped below the chip's cutoff)";
    case ESP_RST_TASK_WDT:  return "TASK_WDT (a task hung/blocked too long)";
    case ESP_RST_INT_WDT:   return "INT_WDT (interrupt watchdog - ISR ran too long)";
    case ESP_RST_WDT:       return "WDT (other watchdog)";
    case ESP_RST_PANIC:     return "PANIC (software crash - exception/assert)";
    case ESP_RST_SW:        return "SW (esp_restart() called)";
    case ESP_RST_DEEPSLEEP: return "DEEPSLEEP (normal wake from deep sleep)";
    case ESP_RST_EXT:       return "EXT (external reset pin)";
    case ESP_RST_SDIO:      return "SDIO";
    default:                return "UNKNOWN";
    }
}

// Called once per boot, right after the "Reset reason" line (see runWakeCycle()) - if the
// previous boot panicked, CONFIG_ESP_COREDUMP_ENABLE_TO_FLASH=y (already the default in this
// arduino-esp32 build - see tools/sdk/esp32s3/sdkconfig in the framework package - and the
// "coredump" partition already present in app3M_fat9M_16MB.csv, this board's partition table)
// means the panic handler already wrote a full ELF-format core dump to flash before rebooting.
// Nothing needed it turned on - this just gets it off the device before something overwrites it:
// the coredump partition holds exactly one dump at a time, so the next panic silently clobbers
// whatever's there.
//
// Two things come out of a found dump:
//   1. A one-line summary (crashing task, PC, exception cause, backtrace addresses) via logLine()/
//      logf() - lands straight in envirocam.log, so it rides along with uploadPendingLogs() and
//      reaches the server without anyone needing SD-card access, which was the whole point of
//      pairing this with that. The addresses alone are enough to pin down the crashing line with
//      `xtensa-esp32s3-elf-addr2line -e <matching .pio build's firmware.elf> <address>` once
//      app_elf_sha256 confirms it's a match for the build in hand.
//   2. The raw dump, copied byte-for-byte from the coredump partition to COREDUMP_DIR, queued for
//      upload the same way images/telemetry are (see uploadPendingCoreDumps()). That's the more
//      useful artifact: fed to `espcoredump.py info_corefile -t elf` (or `idf.py coredump-info`)
//      together with the matching firmware.elf, it gives a full GDB-style backtrace with local
//      variables, not just a handful of addresses.
//
// Either half failing (malloc, SD write) still falls through to the erase at the end - a summary
// or partial dump that made it out is worth more than leaving a bad one in flash forever, and a
// stuck partition would otherwise mean every future crash goes uninspected too.
//
// Forward-declared (defined further down, alongside setupSD()) since this needs it before then.
void ensureDirExists(const String &path);

void checkAndLogCoreDump()
{
    esp_err_t checkErr = esp_core_dump_image_check();
    if (checkErr != ESP_OK) {
        return;   // ESP_ERR_NOT_FOUND is the normal case - no crash since the last upload/erase
    }

    logLine("Core dump found from a previous crash - extracting...");

    esp_core_dump_summary_t *summary = (esp_core_dump_summary_t *)malloc(sizeof(esp_core_dump_summary_t));
    if (summary != nullptr) {
        if (esp_core_dump_get_summary(summary) == ESP_OK) {
            char backtrace[200] = {0};
            int pos = 0;
            for (uint32_t i = 0; i < summary->exc_bt_info.depth && i < 16 && pos < (int)sizeof(backtrace) - 12; i++) {
                pos += snprintf(backtrace + pos, sizeof(backtrace) - pos, "0x%08x ", summary->exc_bt_info.bt[i]);
            }

            logf("Core dump: task=\"%s\" exc_pc=0x%08x exc_cause=%u exc_vaddr=0x%08x elf_sha256=%s backtrace=[%s]%s",
                 summary->exc_task, summary->exc_pc,
                 summary->ex_info.exc_cause, summary->ex_info.exc_vaddr,
                 summary->app_elf_sha256, backtrace,
                 summary->exc_bt_info.corrupted ? " (backtrace flagged corrupted)" : "");
        } else {
            logLine("Core dump present but esp_core_dump_get_summary() failed - saving raw dump only");
        }
        free(summary);
    }

    size_t dumpAddr = 0, dumpSize = 0;
    if (esp_core_dump_image_get(&dumpAddr, &dumpSize) == ESP_OK && dumpSize > 0) {
        const esp_partition_t *coredumpPartition =
            esp_partition_find_first(ESP_PARTITION_TYPE_DATA, ESP_PARTITION_SUBTYPE_DATA_COREDUMP, nullptr);

        if (coredumpPartition != nullptr) {
            ensureDirExists(COREDUMP_DIR);
            char filename[64];
            snprintf(filename, sizeof(filename), "%s/coredump-%lu.elf", COREDUMP_DIR, (unsigned long)millis());

            File dumpFile = SD.open(filename, "w");
            if (dumpFile) {
                uint8_t buf[512];
                size_t remaining = dumpSize;
                size_t offset = 0;
                bool readOk = true;
                while (remaining > 0) {
                    size_t chunk = remaining < sizeof(buf) ? remaining : sizeof(buf);
                    if (esp_partition_read(coredumpPartition, offset, buf, chunk) != ESP_OK) {
                        readOk = false;
                        break;
                    }
                    dumpFile.write(buf, chunk);
                    offset += chunk;
                    remaining -= chunk;
                }
                dumpFile.close();
                logf("Core dump saved to %s (%u bytes)%s", filename, (unsigned)dumpSize,
                     readOk ? "" : " - READ ERROR, file is truncated");
            } else {
                logLine("Failed to open core dump file on SD for writing!");
            }
        } else {
            logLine("No coredump partition found - can't extract raw dump (summary above is all we have)");
        }
    }

    // The partition only ever holds one dump - erase now that we've pulled what we can out of it,
    // so the next crash (if any) isn't silently lost behind this one.
    esp_core_dump_image_erase();
}

bool setCameraPower(bool enable)
{
    static bool started = false;

    if (!started) {
        Wire.begin(BOARD_SDA_PIN, BOARD_SCL_PIN);
        Wire.beginTransmission(0x28);
        if (Wire.endTransmission() != 0) {
            logLine("Camera power chip not found!");
            return false;
        }
    }
    started = true;
    uint8_t vdd[] = {
        0x03,   /*reg address*/
        0x7C,   /*REG03 DVDD1 1.496V*/
        0x7C,   /*REG04 DVDD2 1.496v*/
        0xCA,   /*REG05 AVDD1 3.0V*/
        0xB1    /*REG06 AVDD2 2.8V*/
    };
    Wire.beginTransmission(0x28);
    Wire.write(vdd, sizeof(vdd) / sizeof(vdd[0]));
    Wire.endTransmission();

    uint8_t control[] = {0x0E, 0x0F};
    if (!enable) {
        control[1] = 0x00;
    }
    Wire.beginTransmission(0x28);
    Wire.write(control, sizeof(control) / sizeof(control[0]));
    Wire.endTransmission();

    if (enable) {
        /*
        * Maximize the use of GPIO. No GPIO is assigned to the camera reset pin, so the camera is reset by powering on again.
        * */
        control[1] = 0x00;
        Wire.beginTransmission(0x28);
        Wire.write(control, sizeof(control) / sizeof(control[0]));
        Wire.endTransmission();
        delay(300);
        control[1] = 0x0F;
        Wire.beginTransmission(0x28);
        Wire.write(control, sizeof(control) / sizeof(control[0]));
        Wire.endTransmission();
        delay(100);
    }
    return true;
}

uint16_t get_battery_voltage()
{
    uint16_t vol = analogReadMilliVolts(BOARD_BAT_ADC_PIN) * 2;
    logf("Voltage:%u", vol);
    return vol;
}

// Returns 0 if the board has no solar ADC pin wired up
uint16_t get_solar_voltage()
{
#ifdef BOARD_SOLAR_ADC_PIN
    uint16_t vol = analogReadMilliVolts(BOARD_SOLAR_ADC_PIN) * 2;
    logf("Solar voltage:%u", vol);
    return vol;
#else
    return 0;
#endif
}

// Converts a raw battery voltage reading to an estimated state-of-charge percentage, via
// BATTERY_CURVE above.
uint8_t get_battery_percent(uint16_t mv)
{
    if (mv >= BATTERY_CURVE[0].mv) {
        return 100;
    }
    if (mv <= BATTERY_CURVE[BATTERY_CURVE_LAST].mv) {
        return 0;
    }

    for (size_t i = 0; i < BATTERY_CURVE_LAST; i++) {
        if (mv <= BATTERY_CURVE[i].mv && mv > BATTERY_CURVE[i + 1].mv) {
            float ratio = (float)(mv - BATTERY_CURVE[i].mv) / (float)(BATTERY_CURVE[i + 1].mv - BATTERY_CURVE[i].mv);
            return (uint8_t)(BATTERY_CURVE[i].percent + ratio * (BATTERY_CURVE[i + 1].percent - BATTERY_CURVE[i].percent));
        }
    }
    return 0;
}

// Floors intervalS up to the BATTERY_LOW_INTERVAL_*_S for the lowest BATTERY_LOW_PERCENT_* tier
// batteryPercent is under - e.g. 20% -> at least BATTERY_LOW_INTERVAL_25_S. Never returns less
// than intervalS itself: an already-longer configured interval is left alone.
uint32_t applyLowBatteryIntervalFloor(uint32_t intervalS, uint8_t batteryPercent)
{
    uint32_t floorS = 0;
    if (batteryPercent < BATTERY_LOW_PERCENT_50) {
        floorS = BATTERY_LOW_INTERVAL_50_S;
    }
    if (batteryPercent < BATTERY_LOW_PERCENT_25) {
        floorS = BATTERY_LOW_INTERVAL_25_S;
    }
    if (batteryPercent < BATTERY_LOW_PERCENT_15) {
        floorS = BATTERY_LOW_INTERVAL_15_S;
    }
    return intervalS > floorS ? intervalS : floorS;
}

// Same idea as applyLowBatteryIntervalFloor(), but for configCheckIntervalS, with the gentler
// BATTERY_LOW_CONFIG_CHECK_* tiers: unchanged at 25% and above. 0 (off) stays 0.
uint32_t applyLowBatteryConfigCheckFloor(uint32_t intervalS, uint8_t batteryPercent)
{
    if (intervalS == 0) {
        return 0;
    }
    uint32_t floorS = 0;
    if (batteryPercent < BATTERY_LOW_PERCENT_25) {
        floorS = BATTERY_LOW_CONFIG_CHECK_25_S;
    }
    if (batteryPercent < BATTERY_LOW_PERCENT_15) {
        floorS = BATTERY_LOW_CONFIG_CHECK_15_S;
    }
    return intervalS > floorS ? intervalS : floorS;
}

void set_device_to_sleep()
{
    logLine("Enter esp32 goto deepsleep!");
    esp_sleep_enable_timer_wakeup(TIME_TO_SLEEP * uS_TO_S_FACTOR);
    delay(200);
    esp_deep_sleep_start();
    Serial.println("This will never be printed");
    while (1);
}

// Arduino IDE auto-generates these prototypes from the .ino; a plain .cpp needs them explicit
// since setupSD() below calls both before their definitions further down this file.
void ensureDirExists(const String &path);
void rotateLogIfNeeded();
void markNetworkConfigChangedOnBoard();
time_t readLastSyncTime();

// Needed here since uploadPendingTelemetry()/uploadPendingImages() below call
// captureIfDueDuringUpload(), which calls capturePhoto() - both defined near runWakeCycle()
// further down still.
DatedPath capturePhoto(TelemetryCounts &counts, bool scheduled = true, bool *saved = nullptr);
uint32_t secondsUntilNextCapture();
void captureIfDueDuringUpload(TelemetryCounts &counts, bool nightCheckin);

// One capture+telemetry+upload cycle - see runWakeCycle() further down. setup() runs it once on
// every real boot; loop() calls it again, repeatedly, while parked awake in support mode (see
// DeviceConfig::supportMode) instead of deep-sleeping between cycles.
void runWakeCycle();

// The local, no-connectivity-needed alternative to supportMode for a fresh install - see
// runSetupApWindow() further down.
void runSetupApWindow();
bool initCamera(bool nightLongExposure);
void ensureIrFilter(IrFilter wanted);
bool setIrFilterReversed(bool reversed);
void applyIrFilterDirection();
bool wantNightLongExposure();
void setupCameraNightExposure(sensor_t *s);
void maybeRunSetupApWindow();
void armSetupApWindows();

// Set by sanitizeClockAtBoot() - the raw clock was discarded this boot, so whatever clock session
// came before can't be continued (see updateClockSession()).
bool clockResetThisBoot = false;

// The RTC clock survives deep sleep and soft resets, but after a firmware flash it has come up as
// garbage - field logs 2026-11-30/12-01: -2143248204 s (1902) one time, 2035-07-25 another. Only
// "before 2024" was treated as unsynced, so 2035 passed as a set clock: the log rotated to the
// 2026-11-30 file and pruning then deleted it as 9 years old, images were filed under 2035/ and
// telemetry and an image were uploaded stamped 2035. Anything negative, from 2036 on, or more than
// CLOCK_MAX_AHEAD_OF_LAST_SYNC_S past the last sync is reset to 0, so the normal unsynced-session
// path (re-dated once a real sync happens) takes over.
//
// A wrong-but-plausible clock is caught if it's earlier than the last sync, which a clock that kept
// running can't be (2025-12-23 after an OTA restart on 2026-12-27, which would have filed photos a
// year back had WiFi been down). Only checked once per boot and never after deep sleep, which the
// clock survives: a bad last-sync record must not keep discarding a time set by phone or GPS.
void sanitizeClockAtBoot()
{
    time_t now = time(nullptr);
    if (now >= 0 && now < CLOCK_PLAUSIBLE_AFTER_EPOCH) {
        return;   // ordinary unsynced raw clock (fresh power-on counts up from 1970)
    }

    static bool firstCheckThisBoot = true;
    bool afterReset = firstCheckThisBoot && esp_reset_reason() != ESP_RST_DEEPSLEEP;
    firstCheckThisBoot = false;

    const char *why = nullptr;
    time_t lastSync = readLastSyncTime();
    if (now < 0) {
        why = "before 1970";
    } else if (now >= CLOCK_PLAUSIBLE_BEFORE_EPOCH) {
        why = "2036 or later";
    } else if (lastSync >= CLOCK_PLAUSIBLE_AFTER_EPOCH && lastSync < CLOCK_PLAUSIBLE_BEFORE_EPOCH
               && (int64_t)now > (int64_t)lastSync + CLOCK_MAX_AHEAD_OF_LAST_SYNC_S) {
        why = "over 400 days after the last sync";
    } else if (afterReset && lastSync < CLOCK_PLAUSIBLE_BEFORE_EPOCH
               && (int64_t)now + CLOCK_MAX_BEHIND_LAST_SYNC_S < (int64_t)lastSync) {
        why = "earlier than the last sync";
    }
    if (why == nullptr) {
        return;
    }

    struct timeval zero = {0, 0};
    settimeofday(&zero, nullptr);
    clockResetThisBoot = true;
    logf("Clock read %ld s (%s, last sync %ld) - discarded as garbage, treating as unsynced",
         (long)now, why, (long)lastSync);
}

bool setupSD()
{
    SPI.begin(BOARD_SCK_PIN, BOARD_MISO_PIN, BOARD_MOSI_PIN);

    if (!SD.begin(BOARD_SD_CS_PIN)) {
        Serial.println("Card Mount Failed");
        return false;
    }
    uint8_t cardType = SD.cardType();

    if (cardType == CARD_NONE) {
        Serial.println("No SD card attached");
        return false;
    }

    // Everything above can't go through logLine() yet - the card isn't confirmed writable until
    // this point, and logLine()'s file-write half depends on LOG_DIR already existing.
    ensureDirExists(LOG_DIR);
    sdReady = true;
    sanitizeClockAtBoot();   // before anything below trusts the clock - rotation/pruning first
    rotateLogIfNeeded();

    String cardTypeStr = "UNKNOWN";
    if (cardType == CARD_MMC) {
        cardTypeStr = "MMC";
    } else if (cardType == CARD_SD) {
        cardTypeStr = "SDSC";
    } else if (cardType == CARD_SDHC) {
        cardTypeStr = "SDHC";
    }
    logLine("SD Card Type: " + cardTypeStr);

    uint64_t cardSize = SD.cardSize() / (1024 * 1024);
    logf("SD Card Size: %lluMB", cardSize);
    return true;
}

// Returns 0 if never synced (no file yet, or unreadable)
time_t readLastSyncTime()
{
    File file = SD.open(LAST_SYNC_FILE, "r");
    if (!file) {
        return 0;
    }
    time_t lastSync = (time_t)file.readStringUntil('\n').toInt();
    file.close();
    return lastSync;
}

void writeLastSyncTime(time_t t)
{
    if (t < CLOCK_PLAUSIBLE_AFTER_EPOCH || t >= CLOCK_PLAUSIBLE_BEFORE_EPOCH) {
        logf("Not recording implausible last sync time %ld", (long)t);
        return;
    }
    File file = SD.open(LAST_SYNC_FILE, "w");
    if (file) {
        file.println((long)t);
        file.close();
    } else {
        logLine("Failed to write last sync time!");
    }
}

// Deliberately a plain file rather than an RTC_DATA_ATTR flag (like bootCount) - RTC memory only
// survives deep sleep, not a real power loss, and a device that's lost power while badly
// backlogged is exactly the case this needs to keep working through. A plain timestamp-based
// "just don't update lastSyncTime" approach was considered instead of this, but rejected: it'd
// depend on lastSyncTime staying stale relative to `now`, which a mid-cycle NTP correction (see
// connectWiFiAndSyncTime()) could quietly undermine if it ever jumps the clock backward. An
// explicit flag doesn't care what the clock does at all.
bool readForceSyncFlag()
{
    return SD.exists(FORCE_SYNC_FILE);
}

void setForceSyncFlag()
{
    File file = SD.open(FORCE_SYNC_FILE, "w");
    if (file) {
        file.close();
    } else {
        logLine("Failed to write force sync flag!");
    }
}

void clearForceSyncFlag()
{
    if (SD.exists(FORCE_SYNC_FILE)) {
        SD.remove(FORCE_SYNC_FILE);
    }
}

// See SETUP_AP_ATTEMPTS_FILE's comment above - counts consecutive runSetupApWindow() runs that never
// finished, independent of bootCount (RTC memory, which a panic can wipe).
int readSetupApAttempts()
{
    File file = SD.open(SETUP_AP_ATTEMPTS_FILE, "r");
    if (!file) {
        return 0;
    }
    int attempts = file.parseInt();
    file.close();
    return attempts;
}

void writeSetupApAttempts(int attempts)
{
    File file = SD.open(SETUP_AP_ATTEMPTS_FILE, "w");
    if (file) {
        file.println(attempts);
        file.close();
    } else {
        logLine("Failed to write setup AP attempts count!");
    }
}

// See IMAGE_SEQ_FILE - claims and persists the next sequence number. Written back before the image
// itself, so a crash mid-write can only ever leave a gap in the sequence, never a reuse.
uint32_t nextImageSequence()
{
    uint32_t sequence = 0;
    File file = SD.open(IMAGE_SEQ_FILE, "r");
    if (file) {
        sequence = (uint32_t)file.readStringUntil('\n').toInt();
        file.close();
    }
    sequence++;

    file = SD.open(IMAGE_SEQ_FILE, "w");
    if (file) {
        file.println(sequence);
        file.close();
    } else {
        logLine("Failed to write image sequence number!");
    }
    return sequence;
}

String fileBaseName(const String &path);   // defined below, with the other path helpers

// Highest N among UNSYNCED_CAMERA_DIR/session-N directories, or 0 if none - lets
// updateClockSession() pick an unused id if CLOCK_SESSION_FILE itself has gone missing, rather
// than restarting at 1 and merging new images into an old session (and its offset).
uint32_t highestUnsyncedSessionId()
{
    uint32_t highest = 0;
    File dir = SD.open(UNSYNCED_CAMERA_DIR);
    if (!dir) {
        return 0;
    }
    File entry = dir.openNextFile();
    while (entry) {
        String name = fileBaseName(entry.name());
        if (entry.isDirectory() && name.startsWith("session-")) {
            highest = std::max(highest, (uint32_t)name.substring(8).toInt());
        }
        entry.close();
        entry = dir.openNextFile();
    }
    dir.close();
    return highest;
}

void writeClockSession(uint32_t sessionId, time_t lastRaw)
{
    File file = SD.open(CLOCK_SESSION_FILE, "w");
    if (file) {
        file.printf("%u %ld\n", sessionId, (long)lastRaw);
        file.close();
    } else {
        logLine("Failed to write clock session file!");
    }
}

// See CLOCK_SESSION_FILE. Called at the top of every runWakeCycle(), before any sync attempt.
// Only does anything while the clock is unsynced: the RTC only ever counts *up* within a session,
// so a raw reading below the last one recorded means it restarted - a power loss - and this is
// a new session. onClockSyncedThisWake() records the (huge) synced time as "last seen" once a
// session syncs, so the next unsynced power-on always reads as a new session too.
void updateClockSession()
{
    time_t now = time(nullptr);
    if (now >= CLOCK_PLAUSIBLE_AFTER_EPOCH) {
        return;
    }

    uint32_t sessionId = 0;
    long lastRaw = 0;
    bool haveFile = false;
    File file = SD.open(CLOCK_SESSION_FILE, "r");
    if (file) {
        String line = file.readStringUntil('\n');
        file.close();
        haveFile = sscanf(line.c_str(), "%u %ld", &sessionId, &lastRaw) == 2;
    }

    if (!haveFile) {
        sessionId = highestUnsyncedSessionId() + 1;
        logf("Clock unsynced, no clock session on record - starting session %u", sessionId);
    } else if ((long)now < lastRaw) {
        sessionId++;
        logf("Clock unsynced and restarted since last seen (%ld s -> %ld s) - starting session %u",
             lastRaw, (long)now, sessionId);
    } else if (clockResetThisBoot || lastRaw < 0 || esp_reset_reason() == ESP_RST_POWERON) {
        // A power-on always restarts the clock, and a garbage (negative, or discarded by
        // sanitizeClockAtBoot()) last reading can't be compared against - without this a session
        // last seen at -2085502336 s (1903) "counted up" to a fresh power-on's 1970 and the two
        // were merged under one offset (field log 2026-12-01: a record re-dated to 1960).
        sessionId++;
        logf("Clock unsynced after a power-on or clock reset (last seen %ld s) - starting session %u",
             lastRaw, sessionId);
    }

    writeClockSession(sessionId, now);
    clockSessionId = sessionId;
}

// Returns all-zero counts if never written yet (no file, or unreadable)
TelemetryCounts readCounts()
{
    TelemetryCounts counts = {0, 0};
    File file = SD.open(COUNTS_FILE, "r");
    if (!file) {
        return counts;
    }
    String line = file.readStringUntil('\n');
    file.close();
    if (sscanf(line.c_str(), "%d,%d", &counts.pendingImages, &counts.pendingTelemetry) != 2) {
        counts = {0, 0};   // e.g. an older counts.txt from before uploadedImages/uploadedTelemetry were dropped
    }
    return counts;
}

void writeCounts(const TelemetryCounts &counts)
{
    File file = SD.open(COUNTS_FILE, "w");
    if (file) {
        file.printf("%d,%d\n", counts.pendingImages, counts.pendingTelemetry);
        file.close();
    } else {
        logLine("Failed to write counts file!");
    }
}

// Applies whichever of sleepDuringNight/daytimeStartsAtH/daytimeEndsAtH/utcOffsetMinutes/
// cameraIntervalS/apiUrl/hflip/vflip/autoSyncPeriodS/geoIntervalS/geoLat/geoLon/geoTimeRecorded/
// cameraModel/cameraWarmupFrames/enableLongExposureAtNight/longExposureXclkHz are present in
// `fields` on top of an existing DeviceConfig - used for both
// CONFIG_FILE (on disk) and the Device object nested in an Image/Telemetry API response, so a
// partial payload only touches the fields it mentions. In practice the geo* fields and
// cameraModel only ever come from CONFIG_FILE - the API has no way to know a device's GPS
// position or what sensor is physically fitted, so its Device object never carries them, and
// applyConfigFields() just leaves the current in-memory values alone when called with API JSON.
void applyConfigFields(JsonVariantConst fields, DeviceConfig &config)
{
    config.sleepDuringNight = fields["sleepDuringNight"] | config.sleepDuringNight;
    config.daytimeStartsAtH = fields["daytimeStartsAtH"] | config.daytimeStartsAtH;
    config.daytimeEndsAtH   = fields["daytimeEndsAtH"] | config.daytimeEndsAtH;
    config.utcOffsetMinutes = fields["utcOffsetMinutes"] | config.utcOffsetMinutes;
    config.cameraIntervalS  = fields["cameraIntervalS"] | config.cameraIntervalS;
    config.hflip            = fields["hflip"] | config.hflip;
    config.vflip            = fields["vflip"] | config.vflip;
    config.autoSyncPeriodS  = fields["autoSyncPeriodS"] | config.autoSyncPeriodS;
    config.configCheckIntervalS = fields["configCheckIntervalS"] | config.configCheckIntervalS;
    config.supportMode      = fields["supportMode"] | config.supportMode;
    config.resetSetupApAttempts = fields["resetSetupApAttempts"] | config.resetSetupApAttempts;
    config.geoIntervalS     = fields["geoIntervalS"] | config.geoIntervalS;
    config.geoLat           = fields["geoLat"] | config.geoLat;
    config.geoLon           = fields["geoLon"] | config.geoLon;
    config.cameraWarmupFrames = fields["cameraWarmupFrames"] | config.cameraWarmupFrames;
    config.enableLongExposureAtNight = fields["enableLongExposureAtNight"] | config.enableLongExposureAtNight;
    config.longExposureXclkHz = fields["longExposureXclkHz"] | config.longExposureXclkHz;
    config.irExposureMultiplier = constrain(fields["irExposureMultiplier"] | (int)config.irExposureMultiplier,
                                            1, MAX_IR_EXPOSURE_MULTIPLIER);
    config.irMaxGain = constrain(fields["irMaxGain"] | (int)config.irMaxGain, 1, 64);
    if (!fields["irMode"].isNull()) {
        String irMode = fields["irMode"].as<String>();
        if (irMode == "auto" || irMode == "off" || irMode == "night") {
            config.irMode = irMode;
        }
    }
    config.irColour = fields["irColour"] | config.irColour;
    if (!fields["irFilterDirection"].isNull()) {
        String direction = fields["irFilterDirection"].as<String>();
        if (direction == "auto" || direction == "normal" || direction == "reversed") {
            config.irFilterDirection = direction;
        }
    }
    if (!fields["apiUrl"].isNull()) {
        String apiUrl = fields["apiUrl"].as<String>();
        if (apiUrl.length() > 0) {
            config.apiUrl = apiUrl;
        }
    }
    if (!fields["apn"].isNull()) {
        config.apn = fields["apn"].as<String>();
    }
    if (!fields["geoTimeRecorded"].isNull()) {
        config.geoTimeRecorded = fields["geoTimeRecorded"].as<String>();
    }
    if (!fields["cameraModel"].isNull()) {
        String cameraModel = fields["cameraModel"].as<String>();
        if (cameraModel.length() > 0) {
            config.cameraModel = cameraModel;
        }
    }
}

// Returns DEFAULT_* values (see DeviceConfig) if CONFIG_FILE doesn't exist yet or won't parse -
// i.e. before the API has ever handed back a Device config.
DeviceConfig readDeviceConfig()
{
    DeviceConfig config;

    File file = SD.open(CONFIG_FILE, "r");
    if (!file) {
        logLine(CONFIG_FILE " not found - using default config");
        return config;
    }

    DynamicJsonDocument doc(1536);   // keys are copied when parsing from a File - 1024 was getting tight
    DeserializationError err = deserializeJson(doc, file);
    file.close();

    if (err) {
        logf("Failed to parse " CONFIG_FILE ": %s - using default config", err.c_str());
        return config;
    }

    applyConfigFields(doc, config);
    // Deliberately not in applyConfigFields() - see DeviceConfig::wifiEnabled.
    config.wifiEnabled = doc["wifiEnabled"] | config.wifiEnabled;
    config.cellularEnabled = doc["cellularEnabled"] | config.cellularEnabled;
    return config;
}

void writeDeviceConfig(const DeviceConfig &config)
{
    DynamicJsonDocument doc(1536);   // keys are copied when parsing from a File - 1024 was getting tight
    doc["sleepDuringNight"] = config.sleepDuringNight;
    doc["daytimeStartsAtH"] = config.daytimeStartsAtH;
    doc["daytimeEndsAtH"] = config.daytimeEndsAtH;
    doc["utcOffsetMinutes"] = config.utcOffsetMinutes;
    doc["cameraIntervalS"] = config.cameraIntervalS;
    doc["apiUrl"] = config.apiUrl;
    doc["apn"] = config.apn;
    doc["hflip"] = config.hflip;
    doc["vflip"] = config.vflip;
    doc["autoSyncPeriodS"] = config.autoSyncPeriodS;
    doc["configCheckIntervalS"] = config.configCheckIntervalS;
    doc["supportMode"] = config.supportMode;
    doc["resetSetupApAttempts"] = config.resetSetupApAttempts;
    doc["geoIntervalS"] = config.geoIntervalS;
    doc["geoLat"] = config.geoLat;
    doc["geoLon"] = config.geoLon;
    doc["geoTimeRecorded"] = config.geoTimeRecorded;
    doc["cameraModel"] = config.cameraModel;
    doc["cameraWarmupFrames"] = config.cameraWarmupFrames;
    doc["enableLongExposureAtNight"] = config.enableLongExposureAtNight;
    doc["longExposureXclkHz"] = config.longExposureXclkHz;
    doc["irMode"] = config.irMode;
    doc["irFilterDirection"] = config.irFilterDirection;
    doc["irColour"] = config.irColour;
    doc["irExposureMultiplier"] = config.irExposureMultiplier;
    doc["irMaxGain"] = config.irMaxGain;
    doc["wifiEnabled"] = config.wifiEnabled;
    doc["cellularEnabled"] = config.cellularEnabled;

    File file = SD.open(CONFIG_FILE, "w");
    if (file) {
        serializeJson(doc, file);
        file.close();
        logLine("Config written to " CONFIG_FILE);
    } else {
        logLine("Failed to write config file!");
    }
}

// Parses the JSON body of an Image/Telemetry POST response and refreshes config + CONFIG_FILE
// if the device's config in the API has changed. ImageController/TelemetryController return
// the created row plus its related Device - the same place supportMode/hibernateMode/etc.
// already live for the Raspberry Pi units (see scripts/uploadPending.py).
void applyDeviceConfigFromApiResponse(const String &responseBody, DeviceConfig &config)
{
    // The device object (~45 fields, ~2 KB of text) is copied into the document, strings included,
    // since the input is a String - 3072 leaves headroom now it also carries the OTA target fields
    // (version, size, 64-char SHA-256), and 6144 since the ad-hoc capture and remote setup-AP
    // fields (see adhocRequestPending/setupApRequestPending) - generous, as it's only held for the
    // parse. Too small fails the whole parse (NoMemory), not just a field.
    DynamicJsonDocument doc(6144);
    DeserializationError err = deserializeJson(doc, responseBody);
    if (err) {
        logf("Failed to parse API response: %s", err.c_str());
        return;
    }

    JsonVariant device = doc["device"];
    if (device.isNull()) {
        logLine("API response had no device config to apply");
        return;
    }
    lastConfigCheckUtc = time(nullptr);   // any config delivery counts as a check - see configCheckDue()
    if (!device["networkConfigRevision"].isNull()) {
        g_serverNetworkRevision = device["networkConfigRevision"].as<long>();
    }
    if (!device["targetFirmwareVersion"].isNull()) {
        g_otaTarget.seen = true;
        g_otaTarget.id = device["targetFirmwareId"] | 0L;
        g_otaTarget.version = device["targetFirmwareVersion"] | "";
        g_otaTarget.size = device["targetFirmwareSize"] | 0UL;
        g_otaTarget.sha256 = device["targetFirmwareSha256"] | "";
        g_otaTarget.sha256.toLowerCase();
        g_otaTarget.allowOverCellular = device["allowFirmwareOverCellular"] | true;
    }
    // See adhocRequestPending. A request with no AdhocCaptureRequestedAt is done or withdrawn.
    if (!device["adhocCaptureRequestId"].isNull()) {
        uint32_t requestId = device["adhocCaptureRequestId"] | 0UL;
        bool outstanding = !device["adhocCaptureRequestedAt"].isNull();
        if (outstanding && requestId != 0 && requestId != adhocRequestFinished) {
            if (requestId != adhocRequestPending) {
                logf("Ad-hoc capture requested (request %u)", (unsigned)requestId);
                adhocRequestPending = requestId;
                adhocCaptureAttempts = 0;
            }
        } else if (!outstanding && adhocRequestPending != 0) {
            logf("Ad-hoc capture request %u no longer outstanding on the server - dropping it",
                 (unsigned)adhocRequestPending);
            adhocRequestPending = 0;
        }
    }

    // See setupApRequestPending. As above, no SetupApRequestedAt means done or withdrawn.
    if (!device["setupApRequestId"].isNull()) {
        uint32_t requestId = device["setupApRequestId"] | 0UL;
        bool outstanding = !device["setupApRequestedAt"].isNull();
        if (outstanding && requestId != 0 && requestId != setupApRequestFinished) {
            if (requestId != setupApRequestPending) {
                logf("Setup AP window requested remotely (request %u) - opening it next wake", (unsigned)requestId);
                setupApRequestPending = requestId;
            }
        } else if (!outstanding && setupApRequestPending != 0) {
            logf("Setup AP request %u withdrawn on the server - dropping it", (unsigned)setupApRequestPending);
            setupApRequestPending = 0;
        }
    }

    // Any config response means this boot reached the API - enough to keep a trial firmware.
    otaConfirmTrialIfPending();

    DeviceConfig newConfig = config;
    applyConfigFields(device, newConfig);

    if (newConfig.sleepDuringNight != config.sleepDuringNight ||
        newConfig.daytimeStartsAtH != config.daytimeStartsAtH ||
        newConfig.daytimeEndsAtH != config.daytimeEndsAtH ||
        newConfig.utcOffsetMinutes != config.utcOffsetMinutes ||
        newConfig.cameraIntervalS != config.cameraIntervalS ||
        newConfig.apiUrl != config.apiUrl ||
        newConfig.apn != config.apn ||
        newConfig.hflip != config.hflip ||
        newConfig.vflip != config.vflip ||
        newConfig.autoSyncPeriodS != config.autoSyncPeriodS ||
        newConfig.configCheckIntervalS != config.configCheckIntervalS ||
        newConfig.supportMode != config.supportMode ||
        newConfig.resetSetupApAttempts != config.resetSetupApAttempts ||
        newConfig.geoIntervalS !=config.geoIntervalS ||
        newConfig.cameraWarmupFrames != config.cameraWarmupFrames ||
        newConfig.enableLongExposureAtNight != config.enableLongExposureAtNight ||
        newConfig.longExposureXclkHz != config.longExposureXclkHz ||
        newConfig.irMode != config.irMode ||
        newConfig.irFilterDirection != config.irFilterDirection ||
        newConfig.irColour != config.irColour ||
        newConfig.irExposureMultiplier != config.irExposureMultiplier ||
        newConfig.irMaxGain != config.irMaxGain
) {
        config = newConfig;
        writeDeviceConfig(config);
        logLine("Config updated from API");
    }
}

// CR/LF are never valid in an SSID we'd join or a WPA passphrase (printable ASCII only).
String stripCrLf(String value)
{
    value.replace("\r", "");
    value.replace("\n", "");
    return value;
}

// The WiFi network to join - WIFI_CREDENTIALS_FILE if an installer has set one from the setup AP
// page (see the "/wifi" handler in runSetupApWindow()), otherwise the compiled-in WIFI_SSID/
// WIFI_PASSWORD from secrets.cpp. Returns true if the SD override was used. There's deliberately
// no fallback to the compiled-in network if the override fails to connect - it supersedes it
// outright. Recovery from a mistyped one is the setup AP page again, or deleting the file.
bool readWifiCredentials(String &ssid, String &password)
{
    ssid = WIFI_SSID;
    password = WIFI_PASSWORD;

    File file = SD.open(WIFI_CREDENTIALS_FILE, "r");
    if (!file) {
        return false;
    }
    DynamicJsonDocument doc(256);
    DeserializationError err = deserializeJson(doc, file);
    file.close();
    if (err || doc["ssid"].as<String>().length() == 0) {
        logf("Ignoring unreadable " WIFI_CREDENTIALS_FILE " (%s) - using built-in WiFi network", err ? err.c_str() : "no ssid");
        return false;
    }
    // CR/LF stripped - see stripCrLf(). A file written from a server config before that fix can
    // still hold "<password>\r\n".
    ssid = stripCrLf(doc["ssid"].as<String>());
    password = stripCrLf(doc["password"].as<String>());
    return true;
}

void noteClockSetFromSource(const char *source);

// Most recent STA disconnect reason (wifi_err_reason_t) and how many were reported during the
// current connectWiFiAndSyncTime() attempt - set from the WiFi event task.
volatile uint8_t g_wifiLastDisconnectReason = 0;
volatile uint16_t g_wifiDisconnectCount = 0;

// Plain-English version of the reasons that actually come up when joining fails, so a timeout in
// the log says *why* (2026-12-01: an iPhone hotspot failed silently twice - wrong apostrophe in
// the name, then no password).
const char *wifiDisconnectReasonHint(uint8_t reason)
{
    switch (reason) {
        case 0:   return "no failure reported - joined but got no IP address (DHCP)?";
        case 201: return "NO_AP_FOUND - network name not seen: check the exact spelling (apostrophes!) and that it's 2.4 GHz (iPhone: turn on Maximize Compatibility)";
        case 202: return "AUTH_FAIL - wrong password?";
        case 15:  return "4WAY_HANDSHAKE_TIMEOUT - wrong password?";
        case 204: return "HANDSHAKE_TIMEOUT - wrong password?";
        case 2:   return "AUTH_EXPIRE - wrong password, or weak signal?";
        case 203: return "ASSOC_FAIL - network found but refused us";
        case 205: return "CONNECTION_FAIL - network found but couldn't connect";
        case 200: return "BEACON_TIMEOUT - signal lost (weak signal?)";
        case 8:   return "ASSOC_LEAVE - disconnected";
        default:  return "see wifi_err_reason_t";
    }
}

bool connectWiFiAndSyncTime()
{
    String ssid, password;
    bool fromSd = readWifiCredentials(ssid, password);
    String knownSsid;
    File knownFile = SD.open(WIFI_KNOWN_NETWORK_FILE, "r");
    if (knownFile) {
        knownSsid = knownFile.readStringUntil('\n');
        knownSsid.trim();   // println() wrote "\r\n"
        knownFile.close();
    }
    bool knownNetwork = knownSsid == ssid;
    uint32_t timeoutMs = knownNetwork ? WIFI_CONNECT_TIMEOUT_MS : WIFI_NEW_NETWORK_TIMEOUT_MS;
    logf("Connecting to WiFi: %s (%s%s)", ssid.c_str(), fromSd ? "set on device" : "built-in",
         knownNetwork ? "" : ", new network - allowing longer");
    g_wifiLastDisconnectReason = 0;
    g_wifiDisconnectCount = 0;
    wifi_event_id_t disconnectEventId = WiFi.onEvent([](WiFiEvent_t event, WiFiEventInfo_t info) {
        g_wifiLastDisconnectReason = info.wifi_sta_disconnected.reason;
        g_wifiDisconnectCount++;
    }, ARDUINO_EVENT_WIFI_STA_DISCONNECTED);
    WiFi.mode(WIFI_STA);
    WiFi.begin(ssid.c_str(), password.c_str());

    uint32_t startTime = millis();
    while (WiFi.status() != WL_CONNECTED) {
        if (millis() - startTime > timeoutMs) {
            Serial.println();
            WiFi.removeEvent(disconnectEventId);
            uint8_t reason = g_wifiLastDisconnectReason;
            logf("WiFi connect timed out after %u s! Last reason %u: %s (%u failed attempts)",
                 (unsigned)(timeoutMs / 1000), (unsigned)reason, wifiDisconnectReasonHint(reason),
                 (unsigned)g_wifiDisconnectCount);
            return false;
        }
        delay(250);
        Serial.print(".");   // progress dots - serial only, not worth a timestamped line each
    }
    Serial.println();
    WiFi.removeEvent(disconnectEventId);
    logf("WiFi connected in %.1f s, IP: %s", (millis() - startTime) / 1000.0f, WiFi.localIP().toString().c_str());
    if (!knownNetwork) {
        File f = SD.open(WIFI_KNOWN_NETWORK_FILE, "w");
        if (f) {
            f.println(ssid);
            f.close();
        }
    }

    // NTP costs 2-4 s per wake (esp32 2/3 config checks, 2026-12-03) - up to a third of a WiFi
    // config-check wake at one a minute - while the clock only drifts ~0.2-0.3 s a minute
    // (see the "Clock drift" lines), so a clock set from any outside source within the last
    // NTP_RESYNC_INTERVAL_S is kept as-is. Only when it was already plausible at wake start: an
    // unsynced clock (first boot, post-flash) always syncs. GMT_OFFSET_SEC is 0, so skipping
    // configTime() doesn't leave the wrong timezone behind.
    if (wakeClockWasSet && lastClockSetRealMs > 0) {
        struct timeval nowTv;
        gettimeofday(&nowTv, nullptr);
        int64_t sinceSetS = ((int64_t)nowTv.tv_sec * 1000 + nowTv.tv_usec / 1000 - lastClockSetRealMs) / 1000;
        if (sinceSetS >= 0 && sinceSetS < NTP_RESYNC_INTERVAL_S) {
            logf("Clock set %lld min ago - skipping NTP this wake", (long long)(sinceSetS / 60));
            return true;
        }
    }

    // Waits on SNTP's own status rather than getLocalTime(), which returns as soon as the clock
    // merely looks plausible - with a clock that was already set, that was immediately, with the
    // stale time, and SNTP's answer only landed some time after. Reset first so a COMPLETED left
    // over from an earlier support-mode cycle can't be mistaken for this one.
    sntp_set_sync_status(SNTP_SYNC_STATUS_RESET);
    configTime(GMT_OFFSET_SEC, DAY_LIGHT_OFFSET_SEC, NTP_SERVER);

    uint32_t ntpStart = millis();
    bool ntpAnswered = false;
    while (millis() - ntpStart < NTP_SYNC_TIMEOUT_MS) {
        if (sntp_get_sync_status() == SNTP_SYNC_STATUS_COMPLETED) {
            ntpAnswered = true;
            break;
        }
        delay(50);
    }

    struct tm timeinfo;
    if (!ntpAnswered) {
        if (!localTimeIfSynced(&timeinfo)) {
            logLine("Failed to obtain time from NTP server!");
            return false;
        }
        // Same outcome as before this waited on SNTP (getLocalTime() would have "succeeded" here
        // anyway), so the sync schedule is unchanged - SNTP may still correct the clock later.
        logf("NTP didn't answer within %d ms - carrying on with the existing clock", NTP_SYNC_TIMEOUT_MS);
        return true;
    }

    noteClockSetFromSource("NTP");
    localTimeIfSynced(&timeinfo);
    logf("Time synced: %04d-%02d-%02d %02d:%02d:%02d",
         timeinfo.tm_year + 1900, timeinfo.tm_mon + 1, timeinfo.tm_mday,
         timeinfo.tm_hour, timeinfo.tm_min, timeinfo.tm_sec);
    return true;
}

// Splits an absolute path into its non-empty segments, e.g. "/a/b/c" -> ["a","b","c"].
std::vector<String> splitPath(const String &path)
{
    std::vector<String> segments;
    int start = 0;
    while (start < (int)path.length()) {
        int slashIdx = path.indexOf('/', start);
        String segment = (slashIdx >= 0) ? path.substring(start, slashIdx) : path.substring(start);
        if (segment.length() > 0) {
            segments.push_back(segment);
        }
        if (slashIdx < 0) {
            break;
        }
        start = slashIdx + 1;
    }
    return segments;
}

// SD.mkdir() on this SD library only creates one level at a time - unlike "mkdir -p", it fails
// if the parent doesn't already exist. Walks `path` component by component, creating whichever
// levels are missing.
void ensureDirExists(const String &path)
{
    String current = "";
    for (const String &segment : splitPath(path)) {
        current += "/" + segment;
        if (!SD.exists(current)) {
            if (!SD.mkdir(current)) {
                logf("Failed to create directory %s", current.c_str());
            }
        }
    }
}

// Everything before the final '/' in `path` - used to make sure a destination's parent
// directories exist before SD.rename() into it (rename, like mkdir, doesn't create missing
// parents on this SD library).
String parentDir(const String &path)
{
    int slashIdx = path.lastIndexOf('/');
    return (slashIdx > 0) ? path.substring(0, slashIdx) : "/";
}

// The last path segment, e.g. "/a/b/c.jpg" -> "c.jpg".
String fileBaseName(const String &path)
{
    int slashIdx = path.lastIndexOf('/');
    return (slashIdx >= 0) ? path.substring(slashIdx + 1) : path;
}

// "session-0005" - see CLOCK_SESSION_FILE.
String clockSessionDirName(uint32_t sessionId)
{
    char buf[16];
    snprintf(buf, sizeof(buf), "session-%04u", sessionId);
    return String(buf);
}

// The yyyy/mm/dd/hh bucket and yyyymmdd-hhmmss[-sequence] leaf for `t` (UTC - the sketch runs
// GMT_OFFSET_SEC = 0). Works on any value, real or not - getDatedPath() relies on that for the
// unsynced case, and reconcileUnsyncedDir() for re-filing a capture under its corrected time.
// sequence 0 means "no suffix" (telemetry).
DatedPath datedPathForTime(time_t t, uint32_t sequence)
{
    struct tm timeinfo;
    gmtime_r(&t, &timeinfo);

    char dirBuf[16];
    snprintf(dirBuf, sizeof(dirBuf), "%04d/%02d/%02d/%02d",
              timeinfo.tm_year + 1900, timeinfo.tm_mon + 1, timeinfo.tm_mday, timeinfo.tm_hour);

    char leafBuf[32];
    snprintf(leafBuf, sizeof(leafBuf), "%04d%02d%02d-%02d%02d%02d",
              timeinfo.tm_year + 1900, timeinfo.tm_mon + 1, timeinfo.tm_mday,
              timeinfo.tm_hour, timeinfo.tm_min, timeinfo.tm_sec);
    if (sequence > 0) {
        size_t len = strlen(leafBuf);
        snprintf(leafBuf + len, sizeof(leafBuf) - len, "-%06u", sequence);
    }

    DatedPath result;
    result.dirPath = String(dirBuf);
    result.leafName = String(leafBuf);
    result.synced = true;
    return result;
}

// Unlike the old getLocalTime()-based version (which refused anything before 2016), always uses
// whatever the clock says - an unsynced clock's 1970-based value is still a usable "seconds since
// power-on" reading, which is exactly what reconcileUnsyncedDir() needs to recover the real
// time later. Such a path comes back with synced = false and a session-NNNN/ prefix so callers
// can keep it apart from real timestamps.
DatedPath getDatedPath(uint32_t sequence = 0)
{
    time_t now = time(nullptr);
    DatedPath result = datedPathForTime(now, sequence);
    if (now < CLOCK_PLAUSIBLE_AFTER_EPOCH) {
        result.dirPath = clockSessionDirName(clockSessionId) + "/" + result.dirPath;
        result.synced = false;
    }
    return result;
}

// Parses a path built from a DatedPath (e.g. ".../2026/08/13/14/20260813-140530.jpeg") back into
// an ISO8601 timestamp - the inverse of getDatedPath(), needed when uploading images (unlike
// telemetry, which already carries its own timestamp inside the file). The leaf name alone
// carries the full yyyymmdd-hhmmss (any "-<sequence>" suffix after it is ignored), so this doesn't
// need to consult the yyyy/mm/dd/hh directory segments at all.
String parseTimestampFromPath(const String &path)
{
    String leaf = fileBaseName(path);
    int dotIdx = leaf.lastIndexOf('.');
    String stamp = (dotIdx >= 0) ? leaf.substring(0, dotIdx) : leaf;   // "yyyymmdd-hhmmss"
    if (stamp.length() < 15) {
        return "unknown";   // e.g. the old "unsynced/boot-N" fallback name from earlier firmware
    }

    return stamp.substring(0, 4) + "-" + stamp.substring(4, 6) + "-" + stamp.substring(6, 8)
           + "T" + stamp.substring(9, 11) + ":" + stamp.substring(11, 13) + ":" + stamp.substring(13, 15) + "Z";
}

// Recursively walks `root` (an absolute SD path), collecting every regular file's full path
// into `paths`. Needed now that telemetry/images live under yyyy/mm/dd/hh buckets rather than
// one flat directory.
//
// Also removes any subdirectory of `root` that turns out to be empty once its own contents have
// been listed. Once a file's uploaded and removed out of its yyyy/mm/dd/hh bucket, nothing ever
// empties that bucket's directories again - left alone they accumulate forever, and this same
// recursive walk (which has to run every single wake, to build the upload list) gets slower and
// slower having to open and list thousands of long-dead empty directories. Pruning here, as this
// function's own post-order step, costs nothing extra - it already has every directory open at
// exactly the moment it can tell whether that directory turned out to be empty. `root` itself is
// never removed, even if empty.
void listFilesRecursive(const String &root, std::vector<String> &paths)
{
    File dir = SD.open(root);
    if (!dir) {
        return;
    }

    File entry = dir.openNextFile();
    while (entry) {
        String fullPath = root + "/" + fileBaseName(entry.name());
        bool isDirectory = entry.isDirectory();
        entry.close();

        if (isDirectory) {
            size_t before = paths.size();
            listFilesRecursive(fullPath, paths);
            if (paths.size() == before) {
                SD.rmdir(fullPath);   // nothing under it (directly or nested) - safe to drop
            }
        } else {
            paths.push_back(fullPath);
        }

        entry = dir.openNextFile();
    }
    dir.close();
}

// Deletes rotated log files (LOG_DIR/envirocam-YYYY-MM-DD.log) older than LOG_RETENTION_DAYS -
// keeps a field unit's SD card from slowly filling up with a whole deployment's worth of daily
// logs. Only called once a day, from rotateLogIfNeeded(), right after that day's file rolls over.
void pruneOldLogs(const struct tm &today)
{
    struct tm todayMidnight = today;
    todayMidnight.tm_hour = todayMidnight.tm_min = todayMidnight.tm_sec = 0;
    time_t todayEpoch = mktime(&todayMidnight);

    std::vector<String> filePaths;
    listFilesRecursive(LOG_DIR, filePaths);

    for (const String &path : filePaths) {
        String name = fileBaseName(path);
        if (!name.startsWith("envirocam-") || !name.endsWith(".log")) {
            continue;   // not a rotated log - e.g. the active LOG_FILE itself
        }

        String datePart = name.substring(String("envirocam-").length(), name.length() - 4);   // strip ".log"
        struct tm fileDate = {};
        if (sscanf(datePart.c_str(), "%d-%d-%d", &fileDate.tm_year, &fileDate.tm_mon, &fileDate.tm_mday) != 3) {
            continue;   // unexpected name - leave it alone rather than guess
        }
        fileDate.tm_year -= 1900;
        fileDate.tm_mon -= 1;
        time_t fileEpoch = mktime(&fileDate);

        int ageDays = (int)((todayEpoch - fileEpoch) / 86400);
        if (ageDays > LOG_RETENTION_DAYS) {
            logLine("Deleting expired log: " + path);
            SD.remove(path);
        }
    }
}

// Rotates LOG_FILE to LOG_DIR/envirocam-YYYY-MM-DD.log once its contents are no longer from
// today, then prunes anything past LOG_RETENTION_DAYS. Kept as plain, uncompressed daily files
// rather than zipped on-device - this unit runs off battery/solar and deep-sleeps almost
// immediately every cycle, so spending CPU-awake time compressing logs isn't worth it; zip them
// up later, off-device, the same way the Raspberry Pi units' logs already get pulled (see
// grabLogs.sh) and rotated (see logs/envirocam-2w-a/timelapse.log.YYYY-MM-DD for that
// convention).
void rotateLogIfNeeded()
{
    struct tm timeinfo;
    if (!localTimeIfSynced(&timeinfo)) {
        return;   // clock not synced yet - retry on a later boot once it is
    }

    char today[11];
    strftime(today, sizeof(today), "%Y-%m-%d", &timeinfo);

    // The first line of the active log always starts with the date it was opened on (see
    // logLine()) - reading it back tells us whether today's entries would land in yesterday's
    // file, without needing a separate marker file to track it.
    File file = SD.open(LOG_FILE, "r");
    if (!file) {
        return;   // no log yet - nothing to rotate
    }
    // The first *dated* line, not just the first line: lines written before the clock was set
    // are stamped "unsynced" (see logLine()), and a log that happened to open with one of those
    // used to get rotated to a junk "envirocam-unsynced S.log" name. Only the first few lines are
    // checked - a file with no dated line near the top is left alone rather than guessed at.
    String logDate = "";
    for (int i = 0; i < 50 && file.available(); i++) {
        String line = file.readStringUntil('\n');
        int y, m, d;
        if (line.length() >= 10 && line[4] == '-' && line[7] == '-' &&
            sscanf(line.c_str(), "%4d-%2d-%2d", &y, &m, &d) == 3) {
            logDate = line.substring(0, 10);
            break;
        }
    }
    file.close();

    if (logDate.length() == 0 || logDate == today) {
        return;   // already logging under today's date (or nothing to date it by)
    }

    // SD.rename() fails when the target already exists - and its result used to go unchecked, so
    // once that happened (e.g. a second log opened on a day that had already been rotated) every
    // single boot logged "Rotated previous day's log" while LOG_FILE just kept growing across days
    // (seen in the field: 1.6 MB, all uploaded as "today's" log). Appending to the existing dated
    // file instead keeps one file per day, and any upload offset already stored against that day
    // stays valid since only new bytes go on the end.
    String rotatedPath = String(LOG_DIR) + "/envirocam-" + logDate + ".log";
    bool rotated = false;
    if (!SD.exists(rotatedPath)) {
        rotated = SD.rename(LOG_FILE, rotatedPath);
    } else {
        File src = SD.open(LOG_FILE, "r");
        File dst = SD.open(rotatedPath, FILE_APPEND);
        if (src && dst) {
            static uint8_t buf[2048];
            bool ok = true;
            size_t got;
            while ((got = src.read(buf, sizeof(buf))) > 0) {
                if (dst.write(buf, got) != got) {
                    ok = false;
                    break;
                }
            }
            src.close();
            dst.close();
            rotated = ok && SD.remove(LOG_FILE);
        } else {
            if (src) src.close();
            if (dst) dst.close();
        }
    }
    if (rotated) {
        logLine("Rotated previous day's log to " + rotatedPath);
    } else {
        logLine("Failed to rotate log to " + rotatedPath + " - still appending to " LOG_FILE);
    }

    pruneOldLogs(timeinfo);
}

// Builds an ISO8601 timestamp, e.g. "2026-08-04T05:30:45Z" - used in telemetry payloads.
// The "Z" assumes GMT_OFFSET_SEC/DAY_LIGHT_OFFSET_SEC are left at 0 (UTC)
String getISO8601Timestamp()
{
    struct tm timeinfo;
    char buf[25];
    if (!localTimeIfSynced(&timeinfo)) {
        return String("unknown");
    }
    strftime(buf, sizeof(buf), "%Y-%m-%dT%H:%M:%SZ", &timeinfo);
    return String(buf);
}

// Like getISO8601Timestamp(), but never "unknown" - an unsynced clock comes out as its raw
// 1970-based value (e.g. "1970-01-01T00:12:34Z"), which reconcileUnsyncedDir() later corrects by
// the session's offset. Telemetry only: anything else that stores a timestamp (geoTimeRecorded,
// the status page) still wants "unknown" rather than a time that looks real but isn't.
String getTelemetryTimestamp()
{
    time_t now = time(nullptr);
    struct tm timeinfo;
    gmtime_r(&now, &timeinfo);
    char buf[25];
    strftime(buf, sizeof(buf), "%Y-%m-%dT%H:%M:%SZ", &timeinfo);
    return String(buf);
}

// Inverse of getISO8601Timestamp() - used to work out how long it's been since the last GPS fix
// (see updateGeoLocationIfDue()). Anything that doesn't parse - e.g. geoTimeRecorded's initial
// empty "never recorded yet" value - maps to 0, same convention as readLastSyncTime()'s "never
// synced".
time_t parseISO8601Timestamp(const String &iso)
{
    struct tm t = {};
    if (sscanf(iso.c_str(), "%d-%d-%dT%d:%d:%dZ",
               &t.tm_year, &t.tm_mon, &t.tm_mday, &t.tm_hour, &t.tm_min, &t.tm_sec) != 6) {
        return 0;
    }
    t.tm_year -= 1900;
    t.tm_mon -= 1;
    return mktime(&t);
}

// Derived from the efuse base MAC, so it's stable and unique per board without needing WiFi to be up
String getDeviceId()
{
    uint64_t chipId = ESP.getEfuseMac();
    char buf[13];
    snprintf(buf, sizeof(buf), "%04X%08X", (uint16_t)(chipId >> 32), (uint32_t)chipId);
    return String(buf);
}

// geoLat/geoLon/geoTimeRecorded are recorded here - at capture time - rather than read fresh from
// deviceConfig at upload time, same reasoning as uptimeSeconds: a GPS fix only actually refreshes
// every geoIntervalS (e.g. hourly), which can be much longer than cameraIntervalS (e.g. every
// minute) or the interval telemetry actually gets uploaded on (see autoSyncPeriodS) - if a moving
// camera captures several telemetry records between GPS fixes and between uploads, each one
// should carry whatever position was current *when it was captured*, not whatever's current when
// the whole backlog finally gets uploaded.
// sleepSeconds: only for the shutdown record written right before deep sleep (see loop()) - the
// sleep about to start, so uptimeSeconds / (uptimeSeconds + sleepSeconds) is this wake's duty
// cycle. -1 (every other record) leaves the field out.
String buildTelemetryJson(const String &timestamp, const String &deviceId, uint16_t voltageMv, uint16_t solarVoltageMv, uint32_t uptimeSeconds,
                          double geoLat, double geoLon, const String &geoTimeRecorded, const TelemetryCounts &counts,
                          int32_t sleepSeconds = -1)
{
    // ESP32-S3 internal die temperature sensor, not ambient temperature.
    // Named temperatureC (rather than temperature_c) to match the field name used for the
    // same quantity elsewhere (API's TelemetryPostModel, Pi's saveTelemetry.py). Rounded to an
    // int here (rather than kept as the raw float reading) since that's what both of those
    // actually store/accept - TemperatureC is an int column, and a decimal value posted to it
    // gets rejected.
    int temperatureC = (int)lroundf(temperatureRead());
    uint8_t batteryPercent = get_battery_percent(voltageMv);

    char json[500];
    snprintf(json, sizeof(json),
             "{\"device_id\":\"%s\",\"timestamp\":\"%s\",\"boot_count\":%d,\"voltage_mv\":%u,\"solar_voltage_mv\":%u,\"temperatureC\":%d,"
             "\"batteryPercent\":%u,\"uptimeSeconds\":%u,"
             "\"geoLat\":%.6f,\"geoLon\":%.6f,\"geoTimeRecorded\":\"%s\","
             "\"pendingImages\":%d,\"pendingTelemetry\":%d}",
             deviceId.c_str(), timestamp.c_str(), bootCount, voltageMv, solarVoltageMv, temperatureC, batteryPercent, uptimeSeconds,
             geoLat, geoLon, geoTimeRecorded.c_str(),
             counts.pendingImages, counts.pendingTelemetry);
    String out(json);
    if (sleepSeconds >= 0) {
        out.remove(out.length() - 1);   // drop the closing brace
        out += ",\"sleepSeconds\":" + String(sleepSeconds) + "}";
    }
    return out;
}

void writeTelemetryFile(const DatedPath &datedPath, const String &json)
{
    // Unsynced telemetry (raw 1970-based timestamp - see getTelemetryTimestamp()) waits in
    // UNSYNCED_TELEMETRY_DIR until reconcileUnsyncedDir() can correct and re-file it.
    String dirPath = String(datedPath.synced ? TELEMETRY_DIR : UNSYNCED_TELEMETRY_DIR) + "/" + datedPath.dirPath;
    ensureDirExists(dirPath);

    String filename = dirPath + "/" + datedPath.leafName + ".json";

    File file = SD.open(filename, "w");
    if (file) {
        file.println(json);
        logf("Telemetry written: %s", json.c_str());
    } else {
        logLine("Failed to write telemetry file!");
    }
    file.close();
}

// Splits apiUrl (e.g. "https://timelapse-dev.azurewebsites.net/api/") into the pieces
// WiFiClient(Secure)::connect() and the manually-built HTTP request need.
ParsedUrl parseApiUrl(const String &url)
{
    ParsedUrl parsed;
    String rest = url;

    if (rest.startsWith("https://")) {
        parsed.https = true;
        rest = rest.substring(8);
    } else if (rest.startsWith("http://")) {
        parsed.https = false;
        rest = rest.substring(7);
    } else {
        parsed.https = true;   // no scheme given - assume https
    }

    int slashIdx = rest.indexOf('/');
    String hostPort = (slashIdx >= 0) ? rest.substring(0, slashIdx) : rest;
    parsed.path = (slashIdx >= 0) ? rest.substring(slashIdx) : "/";

    int colonIdx = hostPort.indexOf(':');
    if (colonIdx >= 0) {
        parsed.host = hostPort.substring(0, colonIdx);
        parsed.port = hostPort.substring(colonIdx + 1).toInt();
    } else {
        parsed.host = hostPort;
        parsed.port = parsed.https ? 443 : 80;
    }
    return parsed;
}

// Renders form fields as a JSON object, purely for Serial logging - what's actually sent on the
// wire is multipart/form-data, not JSON, but JSON is a much easier shape to eyeball when
// troubleshooting why a POST is being rejected (e.g. a field holding a value the API's model
// binder won't accept).
String fieldsToJson(const std::vector<HttpFormField> &fields)
{
    DynamicJsonDocument doc(1024);
    for (const HttpFormField &field : fields) {
        doc[field.name] = field.value;
    }
    String json;
    serializeJson(doc, json);
    return json;
}

// Stops whichever of conn's clients is actually open. secureClient/plainClient are safe to stop
// unconditionally even when never connected (WiFiClient/WiFiClientSecure tolerate that fine), but
// gsmClient is NOT: TinyGsm's GsmClient::stop() dereferences its modem pointer ("at") unconditionally,
// and that pointer is only set by gsmClient.init() - deferred until the first cellular use (see
// conn.gsmClientInited). Calling stop() on a never-inited gsmClient (e.g. every wake that only ever
// used WiFi) crashes with a LoadProhibited panic inside TinyGsmModem::streamClear(). Discovered
// 2026-09-09 from a field coredump backtrace ending in uploadPendingTelemetry() -> gsmClient.stop().
//
// gsmClient is also only stopped when conn is open: stopping an already-closed modem TLS session
// isn't free - TinyGsm sends AT+CCHCLOSE/AT+CCHSTOP regardless and sits out their reply timeouts,
// 5.0 s. That was most of the teardown on every cellular config-check wake (esp32 3, 2026-12-03),
// which closes once after the GET and again at the end of runWakeCycle(). A connect that failed
// partway leaves isOpen false, but gsmClient.connect() stops the socket itself first, and AT+CPOF
// at teardown drops everything anyway.
void closeApiConnection(ApiConnection &conn)
{
    conn.secureClient.stop();
    conn.plainClient.stop();
    if (conn.gsmClientInited && conn.isOpen) {
        conn.gsmClient.stop();
    }
    conn.isOpen = false;
}

// Returns a Client& already connected to api.host:api.port - reusing conn's existing connection
// if it's still alive and already pointed at the same host/port/scheme (the common case within
// one upload batch), otherwise (re)connecting. Returns nullptr if a fresh connect() fails.
Client *connectApiClient(ApiConnection &conn, const ParsedUrl &api)
{
    // On cellular, TLS is terminated on the modem (TinyGsmClientSecure via AT+CCH*), so the same
    // Client& abstraction still applies - postMultipartForm() below doesn't know or care which
    // transport it's streaming over. The API is always https; a plain-http apiUrl only ever
    // happens on WiFi against a local dev box.
    Client &client = (g_uplink == UPLINK_CELL) ? (Client &)conn.gsmClient
                     : api.https               ? (Client &)conn.secureClient
                                               : (Client &)conn.plainClient;

    if (conn.isOpen && conn.host == api.host && conn.port == api.port && conn.https == api.https
        && client.connected()) {
        return &client;   // reuse - no new handshake needed
    }

    if (conn.isOpen) {
        // Either talking to a different host/port/scheme than last time, or the old connection
        // has died - drop it before opening a new one.
        closeApiConnection(conn);
        conn.isOpen = false;
    }

    if (g_uplink == UPLINK_CELL) {
        if (!conn.gsmClientInited) {
            conn.gsmClient.init(&modem, 0);   // SSL sessions use mux 0/1; one connection at a time here
            conn.gsmClientInited = true;
        }
        // No setInsecure() equivalent needed - GsmClientSecureSIM7672 defaults to authmode 0
        // (accept any server cert), matching the WiFi path's secureClient.setInsecure().
    } else if (api.https) {
        conn.secureClient.setInsecure();   // No cert store on-device - trust whatever's presented
    }
    if (!client.connect(api.host.c_str(), api.port)) {
        return nullptr;
    }

    conn.host = api.host;
    conn.port = api.port;
    conn.https = api.https;
    conn.isOpen = true;
    return &client;
}

// Performs a multipart/form-data POST to <apiUrl><endpoint>, with the given form fields plus
// an optional file streamed from SD (pass file=nullptr to omit). Returns the HTTP status code
// (0 if the connection itself failed) and, via responseBody, whatever the server sent back -
// the Image/Telemetry endpoints return the saved row plus its related Device, which is how
// config changes get back to the device (see applyDeviceConfigFromApiResponse) without a
// separate polling mechanism.
//
// Reuses `conn` across calls (see ApiConnection/connectApiClient()) rather than opening a fresh
// TCP+TLS connection every time - a full handshake is several seconds on this hardware, and with
// a backlog of hundreds of records that adds up to sync sessions long enough to be exposed to
// whatever's causing the connection drops seen in the field. Requesting keep-alive only works if
// we know exactly where the response body ends without relying on the connection closing, so this
// tracks Content-Length (or Transfer-Encoding: chunked, already framed unambiguously) - if a
// response has neither, or the server explicitly asks to close, or the body read comes up short,
// the connection is closed here rather than reused, and the next call just reconnects.
// fileLength: bytes to actually send from `file`, starting at its current position - defaults to
// 0, meaning "the whole file from wherever it's currently seeked" (file->size(), same as before
// this parameter existed - every existing caller passes a fresh, unseeked file and wants that).
// uploadPendingLogs() is the one caller that needs an explicit value: it seeks `file` to a byte
// offset first and may only want part of what's left (see its own maxChunk comment), so
// file->size() (the whole file, ignoring both the seek and the cap) would be wrong there.
//
// contentType: written into the file part's Content-Type header - defaults to "image/jpeg" since
// that's what every caller before uploadPendingLogs()/uploadPendingCoreDumps() sends.
// Largest single client.write() handed to the modem on cellular. Each write is one AT+CCHSEND
// round trip (command, wait for ">", data, wait for "+CCHSEND: 0") - field logs (2026-11-30)
// showed ~14-17 KB/s with 1 KB writes against the ~46 KB/s a 460800-baud UART can carry, i.e.
// most of the time went on per-command waiting rather than data. SIMCom don't publish the
// SIM7670G's CCHSEND maximum, so this starts at SEND_CHUNK_MAX and falls back to SEND_CHUNK_MIN
// if the modem rejects it (see clientWriteAll()) - a rejected CCHSEND errors before its ">"
// prompt, so no data has gone out and resending the same bytes smaller is safe.
#define SEND_CHUNK_MAX 2048
#define SEND_CHUNK_MIN 1024
size_t g_sendChunk = SEND_CHUNK_MAX;

// Writes all of buf to client in g_sendChunk pieces. Returns false if any piece can't be sent,
// after which the connection is in an unknown state and must be dropped. WiFi's client takes any
// size, so chunking there is harmless.
bool clientWriteAll(Client &client, const uint8_t *buf, size_t len)
{
    size_t sent = 0;
    while (sent < len) {
        size_t chunk = min(g_sendChunk, len - sent);
        size_t n = client.write(buf + sent, chunk);
        if (n == chunk) {
            sent += n;
            continue;
        }
        if (n == 0 && g_uplink == UPLINK_CELL && g_sendChunk > SEND_CHUNK_MIN && chunk > SEND_CHUNK_MIN) {
            g_sendChunk = SEND_CHUNK_MIN;
            logf("Modem rejected a %u-byte send - dropping to %u-byte sends", (unsigned)chunk, (unsigned)g_sendChunk);
            continue;
        }
        logf("Send failed after %u of %u bytes", (unsigned)sent, (unsigned)len);
        return false;
    }
    return true;
}

bool clientWriteAll(Client &client, const String &text)
{
    return clientWriteAll(client, (const uint8_t *)text.c_str(), text.length());
}

// Logs an API response compactly. A full Telemetry/Image response is ~2 KB of JSON (the saved
// row plus the whole Device config), and logging every one in full made it most of the SD log -
// which then had to go back up over LTE in the log upload. On 200 this logs just the status, the
// saved row's id and the body size (config changes are logged separately by
// applyDeviceConfigFromApiResponse()); anything else logs the body, capped, since that's when
// it's actually needed.
#define API_ERROR_BODY_LOG_MAX 1024
void logApiResponse(const char *label, int statusCode, const String &body)
{
    if (statusCode == 200) {
        String id = "?";
        // A batch response ({"accepted":N,"device":{...}}) has no row id of its own - the first
        // "id" in it is the device's, so report the count instead.
        int acceptedIdx = body.indexOf("\"accepted\":");
        if (acceptedIdx >= 0) {
            logf("%s response (status 200): accepted=%ld, %u bytes", label, body.substring(acceptedIdx + 11).toInt(),
                 (unsigned)body.length());
            return;
        }
        int idx = body.indexOf("\"id\":");
        if (idx >= 0) {
            int start = idx + 5;
            int end = start;
            while (end < (int)body.length() && isdigit((unsigned char)body[end])) {
                end++;
            }
            if (end > start) {
                id = body.substring(start, end);
            }
        }
        logf("%s response (status 200): id=%s, %u bytes", label, id.c_str(), (unsigned)body.length());
        return;
    }
    if (body.length() > API_ERROR_BODY_LOG_MAX) {
        logf("%s response (status %d, %u bytes, first %u shown): %s", label, statusCode, (unsigned)body.length(),
             (unsigned)API_ERROR_BODY_LOG_MAX, body.substring(0, API_ERROR_BODY_LOG_MAX).c_str());
    } else {
        logf("%s response (status %d): %s", label, statusCode, body.c_str());
    }
}

// Reads an HTTP/1.1 response (status line, headers, then a Content-Length or chunked body) off
// `client` into responseBody, and leaves the connection open for reuse unless the response says
// otherwise - see the comment at the end. Shared by postMultipartForm() and getApi().
int readHttpResponse(ApiConnection &conn, Client &client, String &responseBody)
{
    uint32_t start = millis();
    int statusCode = 0;
    bool chunked = false;
    long responseContentLength = -1;      // -1 means "not present in the headers"
    bool serverWantsClose = false;

    // Status line + headers
    while ((client.connected() || client.available()) && millis() - start < 15000) {
        if (!client.available()) {
            continue;
        }
        String line = client.readStringUntil('\n');
        if (line.startsWith("HTTP/1.1")) {
            statusCode = line.substring(9, 12).toInt();
        }
        // Header names are case-insensitive (RFC 7230) - Kestrel/Azure sends Transfer-Encoding
        // rather than Content-Length whenever it doesn't know the body size upfront, which is the
        // normal case for our controller responses; a fixed-size response (or an error page from
        // something in front of Kestrel) is more likely to carry a plain Content-Length instead.
        String lowerLine = line;
        lowerLine.toLowerCase();
        if (lowerLine.startsWith("transfer-encoding:") && lowerLine.indexOf("chunked") >= 0) {
            chunked = true;
        }
        if (lowerLine.startsWith("content-length:")) {
            responseContentLength = lowerLine.substring(15).toInt();
        }
        if (lowerLine.startsWith("connection:") && lowerLine.indexOf("close") >= 0) {
            serverWantsClose = true;
        }
        if (line == "\r") {
            break;   // blank line - end of headers, body follows
        }
    }

    // Body. Keeping the connection open afterward (see the end of this function) is only safe if
    // we know exactly where the body ends without relying on the connection closing to tell us -
    // chunked framing already carries that itself; otherwise Content-Length has to be there.
    responseBody = "";
    bool sawCompleteBody = true;
    if (chunked) {
        // Each chunk is "<hex size>\r\n<size bytes of data>\r\n", repeated until a zero-size
        // chunk terminates the body (optionally followed by trailer headers, then a final
        // blank line). Without this, the raw chunk framing (hex size lines, inter-chunk CRLFs)
        // ends up embedded in responseBody and breaks JSON parsing downstream.
        while (millis() - start < 15000) {
            if (!client.available() && !client.connected()) {
                sawCompleteBody = false;   // connection died mid-body
                break;
            }
            if (!client.available()) {
                continue;
            }
            String sizeLine = client.readStringUntil('\n');
            sizeLine.trim();
            int semicolon = sizeLine.indexOf(';');   // ignore chunk extensions, if any
            if (semicolon >= 0) {
                sizeLine = sizeLine.substring(0, semicolon);
            }
            long chunkSize = strtol(sizeLine.c_str(), nullptr, 16);
            if (chunkSize <= 0) {
                // Terminating "0" chunk - per RFC 7230, the chunked body doesn't actually end
                // until an optional trailer section and a final blank line have gone by too.
                // Leaving those unread was the bug: on Connection: close this didn't matter (the
                // socket just got torn down with them still sitting in it), but with the
                // connection now kept alive for reuse (see connectApiClient()), that leftover
                // blank line became the first thing the *next* request's header parser read,
                // which it mistook for headers already being over - hence a real 200 response
                // with a correct body getting logged as "status 0" with the whole raw response
                // (status line, headers and all) dumped into responseBody as if it were content.
                while (millis() - start < 15000) {
                    if (!client.available()) {
                        if (!client.connected()) {
                            break;
                        }
                        continue;
                    }
                    String trailerLine = client.readStringUntil('\n');
                    if (trailerLine == "\r" || trailerLine.length() == 0) {
                        break;   // blank line - chunked body is now fully consumed
                    }
                }
                break;   // terminating chunk
            }

            long readSoFar = 0;
            while (readSoFar < chunkSize && millis() - start < 15000) {
                if (!client.available()) {
                    continue;
                }
                responseBody += (char)client.read();
                readSoFar++;
            }
            client.readStringUntil('\n');   // consume the CRLF that follows each chunk's data
        }
    } else if (responseContentLength >= 0) {
        long readSoFar = 0;
        while (readSoFar < responseContentLength && millis() - start < 15000) {
            if (!client.available()) {
                if (!client.connected()) {
                    break;   // connection died mid-body
                }
                continue;
            }
            responseBody += (char)client.read();
            readSoFar++;
        }
        sawCompleteBody = (readSoFar >= responseContentLength);
    } else {
        // No framing info at all - the only way to know the body's finished is the connection
        // closing, which rules out reusing it afterward regardless of what the server asked for.
        while ((client.connected() || client.available()) && millis() - start < 15000) {
            if (client.available()) {
                responseBody += (char)client.read();
            }
        }
        serverWantsClose = true;
    }

    // Leave the connection open for the next call to reuse unless something says it shouldn't be:
    // the server asked to close, the body didn't frame itself unambiguously, we came up short
    // reading it, or we never even got a status line at all (statusCode == 0 - e.g. the request
    // timed out with no response, so the connection is left in an unknown state either way).
    if (serverWantsClose || !sawCompleteBody || statusCode == 0) {
        client.stop();
        conn.isOpen = false;
    }
    return statusCode;
}

// One line on the IR board for the setup page and the website. Plain ASCII, as it's sent as a header.
String irStatusText()
{
    return String("filter wiring ") + (irDriver.reversed() ? "reversed" : "normal") + "; "
           + (irLastCheck[0] ? String(irLastCheck) : String("not checked since the last restart"));
}

// Sent on every API request so the server knows what each board runs (Device.FirmwareVersion).
String firmwareHeaders()
{
    return "X-Firmware-Version: " FIRMWARE_VERSION "\r\nX-Firmware-Board: " FIRMWARE_BOARD "\r\n"
           "X-IR-Status: " + (irDriver.present() ? irStatusText() : String("none")) + "\r\n";
}

// extraHeaders: complete "Name: value\r\n" lines, e.g. the device secret (see deviceSecretHeader()).
int postMultipartForm(ApiConnection &conn, const String &apiUrl, const String &endpoint, const std::vector<HttpFormField> &fields,
                       const String &fileFieldName, const String &fileName, File *file, String &responseBody,
                       size_t fileLength = 0, const String &contentType = "image/jpeg", const String &extraHeaders = "")
{
    ParsedUrl api = parseApiUrl(apiUrl);
    String path = api.path;
    if (!path.endsWith("/")) {
        path += "/";
    }
    path += endpoint;

    String boundary = "----ESP32Boundary" + String((uint32_t)millis(), HEX);

    String startPart;
    for (const HttpFormField &field : fields) {
        startPart += "--" + boundary + "\r\n";
        startPart += "Content-Disposition: form-data; name=\"" + field.name + "\"\r\n\r\n";
        startPart += field.value + "\r\n";
    }

    if (file != nullptr) {
        if (fileLength == 0) {
            fileLength = file->size();
        }
        startPart += "--" + boundary + "\r\n";
        startPart += "Content-Disposition: form-data; name=\"" + fileFieldName + "\"; filename=\"" + fileName + "\"\r\n";
        startPart += "Content-Type: " + contentType + "\r\n\r\n";
    }
    // The CRLF before a boundary belongs to the delimiter, not the preceding part. Each field above
    // already ends with one, so only file content (which doesn't) needs it added here - an extra
    // one after a field became part of its value: the network config push's last field arrived
    // as "<password>\r\n", the server stored it, and every later website save sent it back to
    // the board, which couldn't then join WiFi (2026-12-01/02, 4WAY_HANDSHAKE_TIMEOUT).
    String endPart = String(file != nullptr ? "\r\n" : "") + "--" + boundary + "--\r\n";

    size_t contentLength = startPart.length() + fileLength + endPart.length();

    logf("POST %s://%s:%u%s", api.https ? "https" : "http", api.host.c_str(), api.port, path.c_str());

    Client *clientPtr = connectApiClient(conn, api);
    if (clientPtr == nullptr) {
        logf("Connection to %s:%u failed", api.host.c_str(), api.port);
        return 0;
    }
    Client &client = *clientPtr;

    // Request line, headers and the form fields all go out as one write - on cellular each
    // separate print() was its own AT+CCHSEND round trip (see SEND_CHUNK_MAX). Any failed write
    // aborts with the connection dropped: carrying on would leave the server waiting for bytes
    // that never come, and the next request on a reused connection would be misframed.
    String head;
    head.reserve(256 + startPart.length());
    head += "POST " + path + " HTTP/1.1\r\n";
    head += "Host: " + api.host + "\r\n";
    head += "Content-Type: multipart/form-data; boundary=" + boundary + "\r\n";
    head += "Content-Length: " + String((unsigned)contentLength) + "\r\n";
    head += extraHeaders;
    head += firmwareHeaders();
    head += "Connection: keep-alive\r\n\r\n";
    head += startPart;
    bool writeOk = clientWriteAll(client, head);

    if (writeOk && file != nullptr) {
        static uint8_t buffer[SEND_CHUNK_MAX];   // static - too big to want on the loop task's stack
        size_t sent = 0;
        while (writeOk && sent < fileLength && file->available()) {
            size_t len = file->read(buffer, min(g_sendChunk, fileLength - sent));
            if (len == 0) {
                break;
            }
            writeOk = clientWriteAll(client, buffer, len);
            sent += len;
        }
        if (writeOk && sent < fileLength) {
            logf("File ended after %u of %u bytes", (unsigned)sent, (unsigned)fileLength);
            writeOk = false;
        }
    }
    if (writeOk) {
        writeOk = clientWriteAll(client, endPart);
    }
    if (!writeOk) {
        closeApiConnection(conn);
        conn.isOpen = false;
        return 0;
    }

    return readHttpResponse(conn, client, responseBody);
}

// GET <apiUrl><endpointAndQuery> - endpointAndQuery is already URL-encoded by the caller. Returns
// the HTTP status code (0 if the connection itself failed) and the body via responseBody. Reuses
// `conn` the same way postMultipartForm() does.
int getApi(ApiConnection &conn, const String &apiUrl, const String &endpointAndQuery, String &responseBody,
           const String &extraHeaders = "")
{
    ParsedUrl api = parseApiUrl(apiUrl);
    String path = api.path;
    if (!path.endsWith("/")) {
        path += "/";
    }
    path += endpointAndQuery;

    logf("GET %s://%s:%u%s", api.https ? "https" : "http", api.host.c_str(), api.port, path.c_str());

    Client *clientPtr = connectApiClient(conn, api);
    if (clientPtr == nullptr) {
        logf("Connection to %s:%u failed", api.host.c_str(), api.port);
        return 0;
    }
    Client &client = *clientPtr;

    String head = "GET " + path + " HTTP/1.1\r\nHost: " + api.host + "\r\n" + extraHeaders + firmwareHeaders() +
                  "Connection: keep-alive\r\n\r\n";
    if (!clientWriteAll(client, head)) {
        closeApiConnection(conn);
        conn.isOpen = false;
        return 0;
    }
    return readHttpResponse(conn, client, responseBody);
}

// How many images (and, given three telemetry snapshots get written per capture cycle - see
// setup() - three times as many telemetry records) we'd expect to have piled up between one
// WiFi sync and the next, going by the configured capture/sync cadence alone. Used to spot a
// backlog that's grown far larger than that would ever produce (e.g. after being offline for a
// while) - see the "5x expected" checks in uploadPendingTelemetry()/uploadPendingImages() - so a
// single sync doesn't try to drain an enormous queue in one go, and instead keeps at it every
// cycle (see the didConnectWiFi handling in setup()) until it's caught up.
//
// nightCheckin: the cameraIntervalS/autoSyncPeriodS cadence below is a daytime assumption -
// overnight, sleepDuringNight wakes the device roughly once an hour regardless of either setting
// (see computeSleepSeconds()), and nightCheckin (see runWakeCycle()) forces a sync on every one of
// those wakes. So exactly one photo - this wake's own capture - accumulates between one night
// sync and the next, not whatever the daytime ratio would otherwise suggest.
uint32_t expectedImagesPerSync(const DeviceConfig &config, bool nightCheckin)
{
    if (nightCheckin) {
        return 1;
    }

    if (config.cameraIntervalS == 0) {
        return 1;
    }
    uint32_t expected = config.autoSyncPeriodS / config.cameraIntervalS;
    return expected > 0 ? expected : 1;
}

// Uploads every telemetry file still sitting in TELEMETRY_DIR (including ones saved during
// earlier offline cycles), most recent first, deleting each one once the API acknowledges it
// with 200 OK - the API already has the authoritative copy, so there's no reason to keep a second
// one on the SD card taking up space and slowing down the next listFilesRecursive() walk. A
// validation error (400 - the request itself is bad, e.g. a field the API's model binder rejects)
// moves the file to TELEMETRY_HOLDING_DIR instead, so it stops clogging the queue but stays
// around to inspect, and processing continues with the rest of the backlog. Anything else
// (timeouts, connection failures, 5xx) is treated as transient - stops there, leaving that file
// and everything older still queued to retry next time. Also refreshes deviceConfig from the
// response, and reconciles counts.pendingTelemetry against what's actually on disk (see the
// comment at the bottom of this function).
//
// Returns true if it had to break off early because far more than expectedImagesPerSync()*3
// telemetry records have already gone out this cycle - see the didConnectWiFi handling in
// setup(), which uses this to keep reconnecting every cycle until the backlog is back to normal.
//
// nightCheckin: see NIGHT_CHECKIN_UPLOAD_BATCH_MULTIPLIER - widens the flat per-cycle batch cap
// below on overnight check-in wakes, which have far more slack to drain a backlog than a normal
// daytime wake does.
// Reads one pending telemetry file into doc. Returns false - having already deleted the file and
// counted it in filesRemoved - for an empty, unparseable or undated record, which can never upload.
bool loadTelemetryRecord(const String &filePath, DynamicJsonDocument &doc, int &filesRemoved)
{
    File file = SD.open(filePath, "r");
    if (!file) {
        return false;
    }

    if (file.size() == 0) {
        logLine("Empty file - deleting " + filePath);
        file.close();
        SD.remove(filePath);
        filesRemoved++;
        return false;
    }

    DeserializationError err = deserializeJson(doc, file);
    file.close();

    if (err) {
        logf("Failed to parse %s: %s - discarding", filePath.c_str(), err.c_str());
        SD.remove(filePath);
        filesRemoved++;
        return false;
    }

    // Only expected from earlier firmware, which wrote "unknown" here if the clock wasn't
    // synced yet at capture time (unsynced telemetry now goes to UNSYNCED_TELEMETRY_DIR
    // instead, never here). The API rejects that outright and there's no time to recover, so
    // discard it rather than let it fail (and block every older record behind it, since
    // uploads run most-recent-first) every single cycle.
    if (doc["timestamp"].as<String>() == "unknown") {
        logLine("Unknown capture time - deleting " + filePath);
        SD.remove(filePath);
        filesRemoved++;
        return false;
    }
    return true;
}

// Packs the fields that don't have a place of their own in TelemetryPostModel into
// Status, the same way the Pi's saveTelemetry.py packs PiJuice detail in there. geo.lat/
// geo.lon/geo.time-recorded come from THIS record's own geoLat/geoLon/geoTimeRecorded
// (see buildTelemetryJson()) rather than the live `config` - a moving camera can capture
// several telemetry records between GPS fixes and between uploads, so each one needs to
// report the position it actually had at capture time, not whatever's current by the
// time the backlog gets uploaded.
// geoLat/geoLon fall back to 0 automatically (ArduinoJson's .as<double>() on a missing
// key) for telemetry files backlogged from before geo tracking was added; geoTimeRecorded
// needs an explicit isNull() guard, since .as<String>() on a missing key would otherwise
// post the literal string "null". sleep_s is only on the shutdown record (see
// buildTelemetryJson()'s sleepSeconds).
String buildTelemetryStatus(const DynamicJsonDocument &doc)
{
    char sleepPart[32] = "";
    if (!doc["sleepSeconds"].isNull()) {
        snprintf(sleepPart, sizeof(sleepPart), ",\"sleep_s\":%ld", doc["sleepSeconds"].as<long>());
    }
    char status[256];
    snprintf(status, sizeof(status),
             "{\"boot_count\":%d,\"voltage_mv\":%u,\"solar_voltage_mv\":%u,"
             "\"geo.lat\":%.6f,\"geo.lon\":%.6f,\"geo.time-recorded\":\"%s\"%s}",
             doc["boot_count"].as<int>(), doc["voltage_mv"].as<unsigned>(), doc["solar_voltage_mv"].as<unsigned>(),
             doc["geoLat"].as<double>(), doc["geoLon"].as<double>(),
             doc["geoTimeRecorded"].isNull() ? "" : doc["geoTimeRecorded"].as<String>().c_str(), sleepPart);
    return String(status);
}

// Writes one record, as api/Telemetry/Batch expects it (see TelemetryBatchRecord in the API),
// onto the end of the batch file. Same values as the single-record form fields below.
void writeBatchRecord(File &out, const DynamicJsonDocument &doc, bool first)
{
    StaticJsonDocument<512> rec;
    rec["Timestamp"] = doc["timestamp"].as<String>();
    // Rounded defensively - older backlog files may hold a decimal; TemperatureC is an int column.
    rec["TemperatureC"] = (int)lroundf(doc["temperatureC"].as<float>());
    rec["BatteryPercent"] = doc["batteryPercent"].as<int>();
    rec["Status"] = buildTelemetryStatus(doc);
    rec["UptimeSeconds"] = doc["uptimeSeconds"].isNull() ? 0 : doc["uptimeSeconds"].as<long>();
    rec["PendingImages"] = doc["pendingImages"].as<int>();
    rec["PendingTelemetry"] = doc["pendingTelemetry"].as<int>();
    if (!first) {
        out.print(',');
    }
    serializeJson(rec, out);
}

bool uploadPendingTelemetry(const String &deviceId, TelemetryCounts &counts, DeviceConfig &config, bool nightCheckin)
{
    if (!uplinkConnected()) {
        return false;
    }

    // List pending files first and sort them, rather than uploading in whatever order the walk
    // happens to return. Paths are ".../yyyy/mm/dd/hh/yyyymmdd-hhmmss.json", so a lexical sort of
    // the full path is still a chronological sort - descending (rbegin/rend) puts the most recent
    // telemetry first, so the freshest data gets through even if the backlog is large enough to
    // hit the batch limit below.
    std::vector<String> filePaths;
    listFilesRecursive(TELEMETRY_DIR, filePaths);
    std::sort(filePaths.rbegin(), filePaths.rend());

    // *2 since every wake writes two records - one at the start of its work and the shutdown
    // record (see loop()). At night this collapses to 2 (see expectedImagesPerSync()'s
    // nightCheckin case) rather than the daytime cameraIntervalS/autoSyncPeriodS ratio.
    uint32_t expectedTelemetry = expectedImagesPerSync(config, nightCheckin) * 2;
    bool backlogExcessive = false;

    uint32_t telemetryBatchLimit = 1000 * (nightCheckin ? NIGHT_CHECKIN_UPLOAD_BATCH_MULTIPLIER : 1);

    // std::max, not a straight expectedTelemetry*5, so the widened night batch cap above always
    // gets to bind first: with expectedTelemetry now correctly small overnight (3, not whatever
    // the daytime ratio would give), 5x that is smaller than telemetryBatchLimit - without this,
    // this "genuinely excessive" check would fire before the deliberately-widened night cap ever
    // gets used, right back to the bug this replaced.
    uint32_t excessiveTelemetryThreshold = std::max(telemetryBatchLimit, expectedTelemetry * 5);

    // Shared with every other API call this wake - see g_apiConn.
    ApiConnection &conn = g_apiConn;

    int filesRemoved = 0;   // uploaded, empty, or unparseable - anything gone from disk afterwards
    int filesUploaded = 0;

    // Records go up TELEMETRY_BATCH_RECORDS at a time via api/Telemetry/Batch - one HTTPS round
    // trip per batch instead of per record (field log 2026-11-30: 26 records took ~29 s singly
    // over LTE). Falls back to one record per request when:
    //  - the API answers 404 to the batch endpoint (an older deployment without it) - for the
    //    rest of this boot, since nothing will change mid-wake;
    //  - a batch is rejected outright (400) - just that batch's records go singly, so the bad
    //    one gets isolated and moved to TELEMETRY_HOLDING_DIR (below) rather than blocking the
    //    whole backlog.
    // (404 is also what the API returns for an unregistered serial number - falling back is
    // harmless then too, the single posts just get 404s as well.)
    static bool batchUnsupported = false;
    size_t singlesUntil = 0;   // filePaths index below which records go singly (after a 400)

    size_t i = 0;
    bool stop = false;
    while (i < filePaths.size() && !stop) {
        // Support mode only, and skipped entirely during a night check-in - see
        // captureIfDueDuringUpload(). A large telemetry backlog can take a while to drain; this
        // keeps captures on schedule rather than letting them all wait behind it.
        captureIfDueDuringUpload(counts, nightCheckin);

        // Process in batches of 100 (same as the Pi's uploadPendingTelemetry()), widened on an
        // overnight check-in wake - see NIGHT_CHECKIN_UPLOAD_BATCH_MULTIPLIER.
        if ((uint32_t)filesUploaded >= telemetryBatchLimit) {
            logLine("Hit upload batch limit - remaining telemetry will upload next cycle");
            break;
        }

        if ((uint32_t)filesUploaded >= excessiveTelemetryThreshold) {
            logf("Uploaded %d telemetry records this cycle - beyond the %u allowed (~%u expected "
                 "per sync) - stopping early, will keep syncing every cycle until the backlog is "
                 "back to normal", filesUploaded, excessiveTelemetryThreshold, expectedTelemetry);
            backlogExcessive = true;
            break;
        }

        if (!batchUnsupported && i >= singlesUntil) {
            uint32_t room = std::min(telemetryBatchLimit, excessiveTelemetryThreshold) - (uint32_t)filesUploaded;
            size_t maxRecords = std::min((size_t)TELEMETRY_BATCH_RECORDS, (size_t)room);

            std::vector<String> batchPaths;
            size_t j = i;
            File out = SD.open(TELEMETRY_BATCH_SCRATCH_FILE, "w");
            if (!out) {
                logLine("Failed to open " TELEMETRY_BATCH_SCRATCH_FILE " - posting telemetry singly");
                batchUnsupported = true;
                continue;
            }
            out.print('[');
            while (j < filePaths.size() && batchPaths.size() < maxRecords) {
                DynamicJsonDocument doc(400);
                if (loadTelemetryRecord(filePaths[j], doc, filesRemoved)) {
                    writeBatchRecord(out, doc, batchPaths.empty());
                    batchPaths.push_back(filePaths[j]);
                }
                j++;
            }
            out.print(']');
            out.close();

            if (batchPaths.empty()) {
                i = j;   // nothing uploadable in that stretch (all discarded above)
                continue;
            }

            logf("Posting telemetry batch: %u records (%s ... %s)", (unsigned)batchPaths.size(),
                 fileBaseName(batchPaths.back()).c_str(), fileBaseName(batchPaths.front()).c_str());

            File batchFile = SD.open(TELEMETRY_BATCH_SCRATCH_FILE, "r");
            if (!batchFile) {
                logLine("Failed to reopen " TELEMETRY_BATCH_SCRATCH_FILE " - posting telemetry singly");
                batchUnsupported = true;
                continue;
            }
            std::vector<HttpFormField> batchFields = {{"SerialNumber", deviceId}};
            String responseBody;
            int statusCode = postMultipartForm(conn, config.apiUrl, "Telemetry/Batch", batchFields, "Records",
                                               "telemetry.json", &batchFile, responseBody, 0, "application/json");
            batchFile.close();
            SD.remove(TELEMETRY_BATCH_SCRATCH_FILE);
            logApiResponse("Telemetry batch", statusCode, responseBody);

            if (statusCode == 200) {
                for (const String &path : batchPaths) {
                    SD.remove(path);
                }
                filesRemoved += batchPaths.size();
                filesUploaded += batchPaths.size();
                applyDeviceConfigFromApiResponse(responseBody, config);
                logf("Uploaded and deleted %u telemetry records", (unsigned)batchPaths.size());
                i = j;
            } else if (statusCode == 404) {
                logLine("API has no telemetry batch endpoint - posting telemetry singly for this boot");
                batchUnsupported = true;
            } else if (statusCode == 400) {
                logLine("Telemetry batch rejected (400) - retrying its records singly to isolate the bad one");
                singlesUntil = j;
            } else {
                logf("Telemetry batch failed (status %d), will retry next time", statusCode);
                stop = true;
            }
            continue;
        }

        // Single-record path - see the fallback cases above.
        const String filePath = filePaths[i++];
        DynamicJsonDocument doc(400);
        if (!loadTelemetryRecord(filePath, doc, filesRemoved)) {
            continue;
        }

        std::vector<HttpFormField> fields = {
            {"SerialNumber", deviceId},
            {"Timestamp", doc["timestamp"].as<String>()},
            // Defensively rounds rather than trusting the file to already hold an int - older
            // backlog files written before temperatureC was rounded at capture time may still
            // have a decimal value on disk, and TemperatureC is an int column server-side.
            {"TemperatureC", String((int)lroundf(doc["temperatureC"].as<float>()))},
            {"BatteryPercent", doc["batteryPercent"].as<String>()},
            // {"BatteryVoltage", doc["voltage_mv"].as<String>()},
            {"Status", buildTelemetryStatus(doc)},
            // isNull() guard: telemetry files already backlogged from before uptimeSeconds was
            // added to buildTelemetryJson() won't have the key at all - without this they'd post
            // the literal string "null" instead of a number.
            {"UptimeSeconds", doc["uptimeSeconds"].isNull() ? String("0") : doc["uptimeSeconds"].as<String>()},
            {"PendingImages", doc["pendingImages"].as<String>()},
            {"PendingTelemetry", doc["pendingTelemetry"].as<String>()},
        };

        logf("Posting Telemetry: %s", fieldsToJson(fields).c_str());

        String responseBody;
        int statusCode = postMultipartForm(conn, config.apiUrl, "Telemetry", fields, "", "", nullptr, responseBody);

        logApiResponse("Telemetry", statusCode, responseBody);

        if (statusCode == 200) {
            SD.remove(filePath);
            filesRemoved++;
            filesUploaded++;
            applyDeviceConfigFromApiResponse(responseBody, config);
            logf("Uploaded and deleted %s", filePath.c_str());
        } else if (statusCode == 400) {
            // The API rejected the request itself - retrying won't help, and leaving it in place
            // would just block every older (now-behind-it, since most-recent-first) record from
            // ever being tried. Move it aside and keep going rather than losing the rest of the
            // backlog over one bad record.
            String relativePath = filePath.substring(String(TELEMETRY_DIR).length());
            String holdingPath = String(TELEMETRY_HOLDING_DIR) + relativePath;
            ensureDirExists(parentDir(holdingPath));
            SD.rename(filePath, holdingPath);
            filesRemoved++;
            logf("Rejected (400) - moved %s to %s for inspection", filePath.c_str(), holdingPath.c_str());
        } else {
            // Anything else (timeout, connection failure, 5xx) is treated as transient - stop
            // here and leave this file (and everything older, still unprocessed) queued to retry
            // next cycle rather than risk discarding something that might actually go through
            // later.
            logf("Failed to upload %s (status %d), will retry next time", filePath.c_str(), statusCode);
            stop = true;
        }
    }

    // counts.pendingTelemetry is normally just cheap ++/-- bookkeeping (see the increment in
    // setup(), done without touching the SD card so a telemetry snapshot can be written quickly
    // every wake) and drifts over time - e.g. the empty/unparseable-file branches above delete a
    // file without ever having decremented it. listFilesRecursive() above already did a full,
    // authoritative scan of what's really pending, so this is the natural place to correct that
    // drift, without needing a second scan just to do it.
    counts.pendingTelemetry = (int)filePaths.size() - filesRemoved;
    return backlogExcessive;
}

// Uploads every image still sitting in CAMERA_DIR, oldest first, over HTTP to the same API
// endpoint the Raspberry Pi units already post to - imagery isn't published over MQTT, since
// message brokers aren't a great fit for large binary payloads, especially once this moves to
// cellular. Deletes each file once the API acknowledges it with 200 OK - the API already has the
// authoritative copy; stops at the first failure so a flaky connection doesn't reorder the
// backlog (same approach as uploadPendingTelemetry(), including reconciling counts.pendingImages
// against what's actually on disk - see the comment at the bottom of this function).
//
// Returns true if it had to break off early because far more than expectedImagesPerSync()*5
// images have already gone out this cycle - see the didConnectWiFi handling in setup().
//
// nightCheckin: see NIGHT_CHECKIN_UPLOAD_BATCH_MULTIPLIER - widens the flat per-cycle batch cap
// below on overnight check-in wakes, which have far more slack to drain a backlog than a normal
// daytime wake does.
bool uploadPendingImages(const String &deviceId, TelemetryCounts &counts, DeviceConfig &config, bool nightCheckin)
{
    if (!uplinkConnected()) {
        return false;
    }

    std::vector<String> filePaths;
    listFilesRecursive(CAMERA_DIR, filePaths);
    std::sort(filePaths.rbegin(), filePaths.rend());

    // At night this correctly collapses to 1 (see expectedImagesPerSync()'s nightCheckin case)
    // rather than the daytime cameraIntervalS/autoSyncPeriodS ratio.
    uint32_t expectedImages = expectedImagesPerSync(config, nightCheckin);
    bool backlogExcessive = false;

    uint32_t imageBatchLimit = 10 * (nightCheckin ? NIGHT_CHECKIN_UPLOAD_BATCH_MULTIPLIER : 1);

    // std::max - see the matching comment in uploadPendingTelemetry(): with expectedImages now
    // correctly small overnight (1, not whatever the daytime ratio would give), 5x that is smaller
    // than imageBatchLimit, so without this the "genuinely excessive" check would fire before the
    // deliberately-widened night cap ever gets used.
    uint32_t excessiveImagesThreshold = std::max(imageBatchLimit, expectedImages * 5);

    // Shared with every other API call this wake - see g_apiConn.
    ApiConnection &conn = g_apiConn;

    int filesRemoved = 0;   // uploaded or empty - anything gone from disk afterwards
    int filesUploaded = 0;
    for (const String &filePath : filePaths) {
        // Support mode only, and skipped entirely during a night check-in - see
        // captureIfDueDuringUpload(). A large image backlog can take a while to drain, especially
        // over cellular; this keeps captures on schedule rather than letting them all wait behind it.
        captureIfDueDuringUpload(counts, nightCheckin);

        // Process in batches of 10 (same as the Pi's uploadPendingPhotos()), widened on an
        // overnight check-in wake - see NIGHT_CHECKIN_UPLOAD_BATCH_MULTIPLIER.
        if ((uint32_t)filesUploaded >= imageBatchLimit) {
            logLine("Hit upload batch limit - remaining images will upload next cycle");
            break;
        }

        if ((uint32_t)filesUploaded >= excessiveImagesThreshold) {
            logf("Uploaded %d images this cycle - beyond the %u allowed (~%u expected per sync) - "
                 "stopping early, will keep syncing every cycle until the backlog is back to normal",
                 filesUploaded, excessiveImagesThreshold, expectedImages);
            backlogExcessive = true;
            break;
        }

        File file = SD.open(filePath, "r");
        if (!file) {
            continue;
        }

        if (file.size() == 0) {
            logLine("Empty file - deleting " + filePath);
            file.close();
            SD.remove(filePath);
            filesRemoved++;
            continue;
        }

        String timestamp = parseTimestampFromPath(filePath);
        if (timestamp == "unknown") {
            // Only expected from earlier firmware's "unsynced/boot-N" naming (unsynced captures
            // now go to UNSYNCED_CAMERA_DIR, never here). The API rejects an "unknown" Timestamp
            // outright, so there's no point attempting the upload - but don't throw the image
            // away either: park it under UNSYNCED_CAMERA_DIR/unknown/ for manual recovery, where
            // it no longer blocks every older image behind it (uploads run most-recent-first).
            file.close();
            String parkedPath = String(UNSYNCED_CAMERA_DIR) + "/unknown/" + fileBaseName(filePath);
            if (SD.exists(parkedPath)) {
                parkedPath = String(UNSYNCED_CAMERA_DIR) + "/unknown/" + String((uint32_t)millis()) + "-" + fileBaseName(filePath);
            }
            ensureDirExists(parentDir(parkedPath));
            SD.rename(filePath, parkedPath);
            filesRemoved++;
            logf("Unknown capture time - moved %s to %s", filePath.c_str(), parkedPath.c_str());
            continue;
        }

        std::vector<HttpFormField> fields = {
            {"SerialNumber", deviceId},
            {"Timestamp", timestamp},
        };
        // The photo taken for an ad-hoc request (see adhocRequestPending) is the newest file, and
        // uploads go newest first - so it's this wake's first. Sending the id back clears the
        // request on the server.
        uint32_t adhocRequestId = 0;
        if (filesUploaded == 0 && adhocRequestPending != 0 && adhocCapturedFor == adhocRequestPending) {
            adhocRequestId = adhocRequestPending;
            fields.push_back({"AdhocRequestId", String(adhocRequestId)});
        }

        // Size and duration logged so upload speed can be read straight off the log.
        logf("Posting Image: %s (%u bytes)", fieldsToJson(fields).c_str(), (unsigned)file.size());
        uint32_t imagePostStartMs = millis();

        String responseBody;
        size_t imageBytes = file.size();
        int statusCode = postMultipartForm(conn, config.apiUrl, "Image", fields, "File", fileBaseName(filePath), &file, responseBody);
        file.close();
        if (statusCode == 200) {
            uint32_t elapsedMs = millis() - imagePostStartMs;
            logf("Image upload: %u bytes in %.1f s (%.1f KB/s)", (unsigned)imageBytes, elapsedMs / 1000.0,
                 elapsedMs ? imageBytes / 1.024 / elapsedMs : 0.0);
        }

        logApiResponse("Image", statusCode, responseBody);

        if (statusCode == 200) {
            SD.remove(filePath);
            filesRemoved++;
            filesUploaded++;
            if (adhocRequestId != 0) {
                // Before applying the response, which shows the request cleared.
                logf("Ad-hoc capture request %u done", (unsigned)adhocRequestId);
                adhocRequestFinished = adhocRequestId;
                adhocRequestPending = 0;
                adhocCapturedFor = 0;
            }
            applyDeviceConfigFromApiResponse(responseBody, config);
            logf("Uploaded and deleted %s", filePath.c_str());
        } else {
            logf("Failed to upload %s (status %d), will retry next time", filePath.c_str(), statusCode);
            break;
        }
    }

    // See the matching comment in uploadPendingTelemetry() - reconciles counts.pendingImages
    // against the authoritative scan above rather than trusting the cheap ++/-- bookkeeping.
    counts.pendingImages = (int)filePaths.size() - filesRemoved;
    return backlogExcessive;
}

// Uploads every file still sitting in COREDUMP_DIR (see checkAndLogCoreDump()) to the API,
// deleting each one once acknowledged with 200 OK - same delete-on-ack pattern as
// uploadPendingImages()/uploadPendingTelemetry(), so a dump that fails to upload (offline, API
// down) just retries next cycle rather than being lost. In practice this is almost always zero or
// one file - a dump only exists here right after a crash, and checkAndLogCoreDump() only ever
// writes one before the next boot's erase.
// uplinkIsUp: caller-supplied rather than a fresh uplinkConnected() call here - see the comment
// on the equivalent parameter in uploadPendingLogs() below for why.
void uploadPendingCoreDumps(const String &deviceId, DeviceConfig &config, bool uplinkIsUp)
{
    if (!uplinkIsUp) {
        logLine("Uplink down - skipping core dump upload this cycle");
        return;
    }

    std::vector<String> filePaths;
    listFilesRecursive(COREDUMP_DIR, filePaths);
    if (filePaths.empty()) {
        return;
    }

    ApiConnection &conn = g_apiConn;   // shared - see g_apiConn

    for (const String &filePath : filePaths) {
        File file = SD.open(filePath, "r");
        if (!file) {
            continue;
        }

        size_t fileSize = file.size();
        if (fileSize == 0) {
            file.close();
            SD.remove(filePath);
            continue;
        }

        std::vector<HttpFormField> fields = {
            {"SerialNumber", deviceId},
        };

        logf("Posting core dump: %s (%u bytes)", filePath.c_str(), (unsigned)fileSize);

        String responseBody;
        int statusCode = postMultipartForm(conn, config.apiUrl, "Log/CoreDump", fields, "File", fileBaseName(filePath),
                                            &file, responseBody, fileSize, "application/octet-stream");
        file.close();

        logApiResponse("Core dump upload", statusCode, responseBody);

        if (statusCode == 200) {
            SD.remove(filePath);
            logf("Uploaded and deleted %s", filePath.c_str());
        } else {
            logf("Failed to upload %s (status %d), will retry next time", filePath.c_str(), statusCode);
            break;   // same reasoning as uploadPendingImages() - leave the rest queued rather than risk reordering
        }
    }
}

// How far into a given calendar day's log content uploadPendingLogs() has already pushed to the
// API - "<date>,<bytes>", read/written as a single line in LOG_UPLOAD_STATE_FILE. Tracked
// separately from the SD-side rotation (see rotateLogIfNeeded()): the byte offset stays valid
// across a rotation because rotation only renames the file (LOG_FILE -> the dated path), it never
// touches the bytes already written, so "date" here is what tells uploadPendingLogs() which file
// currently holds them.
struct LogUploadState {
    String date;
    size_t offset = 0;
};

// Forward-declared - readLogUploadState() below needs to persist its bootstrap fallback
// immediately (see its comment there), before writeLogUploadState()'s own definition further down.
void writeLogUploadState(const LogUploadState &state);

LogUploadState readLogUploadState()
{
    LogUploadState state;

    File stateFile = SD.open(LOG_UPLOAD_STATE_FILE, "r");
    if (stateFile) {
        String line = stateFile.readStringUntil('\n');
        stateFile.close();
        int comma = line.indexOf(',');
        if (comma > 0) {
            state.date = line.substring(0, comma);
            state.offset = (size_t)line.substring(comma + 1).toInt();
            return state;
        }
        // Temporary - pinning down why this file never seems to advance. Malformed content is
        // otherwise silently treated the same as "no file at all" below.
        logf("Log upload state: %s exists but content unparseable: \"%s\" (%u bytes)",
             LOG_UPLOAD_STATE_FILE, line.c_str(), (unsigned)line.length());
    } else {
        // Temporary, same reason.
        logf("Log upload state: %s not found", LOG_UPLOAD_STATE_FILE);
    }

    // No state file yet (fresh SD card, or this is the first boot with this feature) - start from
    // the end of whatever's already in today's log rather than re-uploading this unit's whole
    // history the first time it runs.
    struct tm timeinfo;
    if (localTimeIfSynced(&timeinfo)) {
        char today[11];
        strftime(today, sizeof(today), "%Y-%m-%d", &timeinfo);
        state.date = String(today);
    }
    File logFile = SD.open(LOG_FILE, "r");
    if (logFile) {
        state.offset = logFile.size();
        logFile.close();
    }

    // Persisted immediately, not just after the first successful send: this fallback runs from
    // inside uploadPendingLogs(), well after most of this cycle's own lines are already written,
    // so state.offset lands close to LOG_FILE's *current* end almost every time it's computed.
    // Without writing it out here, a boot that finds no state file (this one) but then also has
    // nothing new to send (toSend == 0, since offset ~= current EOF) never reaches the write in
    // uploadPendingLogs() either - so the next boot finds no state file again, recomputes the same
    // "now-ish" offset again, and the bootstrap point keeps sliding forever without ever letting
    // any real backlog accumulate for the next boot to see. Writing it here pins the baseline once,
    // so growth after this moment is what the next boot actually finds.
    writeLogUploadState(state);
    return state;
}

void writeLogUploadState(const LogUploadState &state)
{
    File stateFile = SD.open(LOG_UPLOAD_STATE_FILE, "w");
    if (stateFile) {
        stateFile.print(state.date + "," + String((uint32_t)state.offset));
        stateFile.close();
    }
}

// Pushes whatever log content hasn't been sent yet, one chunk at a time, so a unit's recent
// activity - including a checkAndLogCoreDump() summary - can be read from the server without
// needing to pull the SD card. That's the point: the crash-loops that motivated this are exactly
// the situation where someone would otherwise have to open the enclosure to find out what
// happened. Safe to call every wake - a quiet cycle just finds nothing past the stored offset and
// returns immediately.
//
// Appended server-side to one blob per device per calendar day (see LogController.Post) rather
// than re-uploading the whole growing file every time - cellular data isn't free and this file
// only ever grows across a day. See LogUploadState's comment for how the offset survives rotation.
//
// uplinkIsUp: caller-supplied (computed once in runWakeCycle(), reused for both this and
// uploadPendingCoreDumps()) rather than this function calling uplinkConnected() itself. That
// function does a live check on cellular - modem.isGprsConnected() sends two AT commands
// (AT+CGATT? then a localIP() query) - and this is the last of four call sites in one wake cycle
// (after uploadPendingTelemetry()/uploadPendingImages(), which each also call it) that would
// otherwise each independently re-verify the exact same thing via a fresh round trip on modem UART
// traffic already established elsewhere in this codebase as not perfectly reliable. A single flaky
// response to *this* one - the very last check in the cycle - silently skipped every log upload
// with no error logged anywhere: readLogUploadState() (and the state-file bootstrap it persists -
// see its comment) never even ran, since it's called after this check, not before it.
void uploadPendingLogs(const String &deviceId, DeviceConfig &config, bool uplinkIsUp)
{
    if (!uplinkIsUp) {
        logLine("Uplink down - skipping log upload this cycle");
        return;
    }

    LogUploadState state = readLogUploadState();
    if (state.date.length() == 0) {
        logLine("Log upload: clock not synced yet, skipping");
        return;   // nothing sensible to date this upload with, try again next wake
    }

    struct tm timeinfo;
    char today[11] = "";
    if (localTimeIfSynced(&timeinfo)) {
        strftime(today, sizeof(today), "%Y-%m-%d", &timeinfo);
    }

    // rotateLogIfNeeded() (called from setupSD(), before this) already renamed LOG_FILE to the
    // dated path if today's entries would otherwise have landed in yesterday's file - so whichever
    // one of those actually holds state.date's content depends on whether it's still today.
    bool isToday = state.date == String(today);
    String sourcePath = isToday ? String(LOG_FILE) : (String(LOG_DIR) + "/envirocam-" + state.date + ".log");

    File source = SD.open(sourcePath, "r");
    if (!source) {
        // Most likely state.date's rotated file already aged out via pruneOldLogs() - nothing left
        // to send for it. Move on to today so this doesn't get stuck retrying a file that's gone.
        logf("Log upload: couldn't open %s (state date=%s), resetting to today", sourcePath.c_str(), state.date.c_str());
        state.date = String(today);
        state.offset = 0;
        writeLogUploadState(state);
        return;
    }

    size_t fileSize = source.size();
    if (state.offset > fileSize) {
        state.offset = 0;   // stored offset is stale (e.g. state file predates a card swap) - resync from the start
    }

    // Caps how much one wake sends - after several offline days a backlog could be several MB,
    // and this drains it over several wakes rather than holding the modem/HTTP link open (and
    // this cycle's battery draw) for one huge POST. Not a technical ceiling - postMultipartForm()
    // streams the body in 1KB reads regardless of total size, same as the uncapped whole-JPEG
    // uploads in uploadPendingImages() - just a deliberate per-wake time/battery budget. Progress
    // (state.offset) only persists once a chunk fully succeeds, so a bigger value also means more
    // lost progress to resend if the connection drops mid-chunk.
    const size_t maxChunkBytes = 1024 * 1024;
    size_t available = fileSize - state.offset;
    size_t toSend = available < maxChunkBytes ? available : maxChunkBytes;

    // No throttle: the new log goes up on every full sync. There used to be one (hourly, or at
    // 64KB) from when each POST paid its own TLS handshake, but with the shared g_apiConn a
    // 6-minute sync's ~8KB of log costs well under a second on WiFi (a 68KB chunk took ~2 s on
    // esp32 3, 2026-12-03) - and the server copy staying current is worth more than that.
    if (toSend > 0) {
        logf("Log upload: sending %u bytes of %s from offset %u (file %u bytes)", (unsigned)toSend,
             state.date.c_str(), (unsigned)state.offset, (unsigned)fileSize);

        // Copied to a scratch file rather than streamed straight from `source`: when isToday,
        // source IS LOG_FILE, and postMultipartForm() calls logf() internally (its "POST ..."
        // line) partway through - which would open a second, concurrent handle on that same file
        // via logLine()'s own SD.open(LOG_FILE, FILE_APPEND) while source is still mid-read. The
        // SD library doesn't guarantee that's safe. Uploading from a distinct scratch file instead
        // means nothing logf() touches while this function runs is a file this function also has open.
        source.seek(state.offset);
        File scratch = SD.open(LOG_UPLOAD_SCRATCH_FILE, "w");
        // Captured before close() - File::close() nulls the object's internal handle, and its
        // operator bool() reflects that, so re-checking `scratch` itself after closing it (as
        // this used to) is always false regardless of whether the write actually succeeded. That
        // silently skipped the upload below on every single call where there was something to
        // send - see the "Log upload: date=... toSend=..." diagnostic line landing with a
        // legitimately nonzero toSend and nothing at all after it.
        bool scratchWriteOk = false;
        if (scratch) {
            uint8_t buf[512];
            size_t remaining = toSend;
            while (remaining > 0) {
                size_t chunk = remaining < sizeof(buf) ? remaining : sizeof(buf);
                size_t got = source.read(buf, chunk);
                if (got == 0) {
                    break;
                }
                scratch.write(buf, got);
                remaining -= got;
            }
            scratchWriteOk = (remaining == 0);
            scratch.close();
        }
        source.close();

        if (scratchWriteOk) {
            File chunkFile = SD.open(LOG_UPLOAD_SCRATCH_FILE, "r");
            if (chunkFile) {
                std::vector<HttpFormField> fields = {
                    {"SerialNumber", deviceId},
                    {"Date", state.date},
                    {"Offset", String((uint32_t)state.offset)},
                };

                String responseBody;
                int statusCode = postMultipartForm(g_apiConn, config.apiUrl, "Log", fields, "File", state.date + ".log",
                                                    &chunkFile, responseBody, toSend, "text/plain");
                chunkFile.close();
                SD.remove(LOG_UPLOAD_SCRATCH_FILE);

                if (statusCode == 200) {
                    state.offset += toSend;
                    writeLogUploadState(state);
                } else {
                    logf("Log upload failed (status %d), will retry next time", statusCode);
                }
            }
        }
    } else {
        source.close();
    }

    // Fully caught up on a rotated (no longer active) day - move on to today so the next wake
    // starts sending its content instead of re-checking an exhausted dated file every time.
    if (!isToday && state.offset >= fileSize) {
        state.date = String(today);
        state.offset = 0;
        writeLogUploadState(state);
    }
}

// --- Sunrise/sunset calculation -------------------------------------------------------------
// Used by isNightForExposure() below to decide when to switch the camera into its long-exposure
// setup, based on where the sun actually is rather than a fixed clock-hour boundary (see the
// git history of isCurrentlyNight() - a boundary compared in the wrong timezone once caused this
// firmware to apply *daytime* exposure settings right at real dusk, and reliably failed captures
// for the ~40 minutes until it was next disturbed). Ported from the public-domain solar position
// formulas (Jean Meeus, "Astronomical Algorithms") as popularised by mourner/suncalc.js
// (https://github.com/mourner/suncalc) - the same maths behind the Pi units' `suncalc` Python
// package (see scripts/helpers.py's currentPhase()), just the sunrise/sunset pair rather than
// suncalc's full set of twilight phases - see isNightForExposure()'s comment on why only two.
namespace SunCalc {
constexpr double RAD = 3.14159265358979323846 / 180.0;
constexpr double J1970 = 2440588.0;
constexpr double J2000 = 2451545.0;
constexpr double OBLIQUITY = RAD * 23.4397;   // Earth's axial tilt
constexpr double J0 = 0.0009;
constexpr double SUNSET_ALTITUDE_DEG = -0.833;   // standard sunrise/sunset angle - accounts for atmospheric refraction + solar radius

double toDays(time_t utc)
{
    return ((double)utc / 86400.0 - 0.5 + J1970) - J2000;
}

time_t fromJulian(double j)
{
    return (time_t)((j + 0.5 - J1970) * 86400.0);
}

double solarMeanAnomaly(double d) { return RAD * (357.5291 + 0.98560028 * d); }

double eclipticLongitude(double m)
{
    double c = RAD * (1.9148 * sin(m) + 0.02 * sin(2 * m) + 0.0003 * sin(3 * m));  // equation of center
    double p = RAD * 102.9372;                                                     // perihelion of the Earth
    return m + c + p + 3.14159265358979323846;
}

double declination(double l) { return asin(sin(l) * sin(OBLIQUITY)); }   // ecliptic latitude of the sun is ~0
double julianCycle(double d, double lw) { return round(d - J0 - lw / (2 * 3.14159265358979323846)); }
double approxTransit(double ht, double lw, double n) { return J0 + (ht + lw) / (2 * 3.14159265358979323846) + n; }
double solarTransitJ(double ds, double m, double l) { return J2000 + ds + 0.0053 * sin(m) - 0.0069 * sin(2 * l); }

double hourAngle(double h, double phi, double d)
{
    double cosH = (sin(h) - sin(phi) * sin(d)) / (cos(phi) * cos(d));
    if (cosH < -1) cosH = -1;   // sun never sets this day (polar summer) - treat as "always up"
    if (cosH > 1) cosH = 1;     // sun never rises this day (polar winter) - treat as "always down"
    return acos(cosH);
}

// Sunrise/sunset (UTC) for the solar day containing `dayUTC` - pass any instant within the UTC
// calendar day you want (this file always passes local noon-ish of that day, see below, to stay
// well clear of the edges). sunAltitudeDeg is the sun height that counts as rising/setting:
// SUNSET_ALTITUDE_DEG for the real thing, lower for the ends of twilight (-6 = civil).
void sunriseSunset(time_t dayUTC, double latDeg, double lonDeg, time_t &sunriseOut, time_t &sunsetOut,
                   double sunAltitudeDeg)
{
    double lw = RAD * -lonDeg;
    double phi = RAD * latDeg;
    double d = toDays(dayUTC);
    double n = julianCycle(d, lw);
    double ds = approxTransit(0, lw, n);
    double m = solarMeanAnomaly(ds);
    double l = eclipticLongitude(m);
    double dec = declination(l);
    double jNoon = solarTransitJ(ds, m, l);

    double h0 = sunAltitudeDeg * RAD;
    double w0 = hourAngle(h0, phi, dec);
    double a0 = approxTransit(w0, lw, n);
    double jSet = solarTransitJ(a0, m, l);
    double jRise = jNoon - (jSet - jNoon);

    sunriseOut = fromJulian(jRise);
    sunsetOut = fromJulian(jSet);
}
}   // namespace SunCalc

// Whether `nowUTC` falls at night for camera-exposure purposes - i.e. anywhere between a sunset
// and the following sunrise - at (latDeg, lonDeg). Uses DEFAULT_LAT/DEFAULT_LON (Wellington) if
// both are still 0 (no GPS fix yet - see updateGeoLocationIfDue()).
//
// Deliberately checks against the wider sunset/sunrise window rather than a narrower civil-
// twilight one (dusk/dawn, ~20-30 min inside it): the OV5640 lever this firmware has for "night"
// is a coarse on/off switch (see setupCameraNightExposure()), and running it a little longer than
// strictly necessary around the edges of twilight is harmless - it was already confirmed working
// fine under full daylight (see runWakeCycle()'s "nightLongExposure" comment history) - whereas
// running normal daytime auto-exposure a little into real dusk/dawn is exactly what caused the
// failures this replaces. Only two tiers (unlike the Pi's multi-phase dawn/dusk/nautical/night
// ladder - see scripts/helpers.py's currentPhase()) because the OV5640 driver only gives us one
// lever to pull, not the Pi's continuously-variable ExposureTime.
//
// Checks yesterday/today/tomorrow's UTC-calendar-day sunset/sunrise (not just "today's") so a
// local sunset/sunrise landing on a different UTC calendar date than `nowUTC` itself - as it does
// for most of the day, this far from UTC - still gets caught correctly.
//
// sunAltitudeDeg: a lower angle than sunset's narrows "night" to exclude twilight - see
// IR_NIGHT_SUN_ALTITUDE_DEG.
bool isNightForExposure(time_t nowUTC, double latDeg, double lonDeg,
                        double sunAltitudeDeg = SunCalc::SUNSET_ALTITUDE_DEG)
{
    if (latDeg == 0 && lonDeg == 0) {
        latDeg = DEFAULT_LAT;
        lonDeg = DEFAULT_LON;
    }

    time_t todayNoonUTC = (nowUTC / 86400) * 86400 + 43200;
    time_t sunriseYesterday, sunsetYesterday;
    time_t sunriseToday, sunsetToday;
    time_t sunriseTomorrow, sunsetTomorrow;
    SunCalc::sunriseSunset(todayNoonUTC - 86400, latDeg, lonDeg, sunriseYesterday, sunsetYesterday, sunAltitudeDeg);
    SunCalc::sunriseSunset(todayNoonUTC, latDeg, lonDeg, sunriseToday, sunsetToday, sunAltitudeDeg);
    SunCalc::sunriseSunset(todayNoonUTC + 86400, latDeg, lonDeg, sunriseTomorrow, sunsetTomorrow, sunAltitudeDeg);

    if (nowUTC >= sunsetYesterday && nowUTC < sunriseToday) return true;
    if (nowUTC >= sunsetToday && nowUTC < sunriseTomorrow) return true;
    return false;
}

// --- Fixed-offset local time --------------------------------------------------------------
// Only used for daytimeStartsAtH/daytimeEndsAtH (see isOutsideWorkingHours()) - everything else
// in this firmware (logs, ISO8601 fields, isNightForExposure() above) deliberately stays in UTC.
// mktime()/gmtime_r() below are used purely as epoch<->calendar-field converters, not for their
// usual local-timezone behaviour - this firmware never sets a timezone (GMT_OFFSET_SEC/
// DAY_LIGHT_OFFSET_SEC are left at 0), so the C library treats both as UTC, which is exactly what
// lets the manual `+ utcOffsetMinutes` shift below stand in for a real timezone conversion.

// UTC time_t -> wall-clock fields at `utcOffsetMinutes`.
void utcToLocalTm(time_t utc, int utcOffsetMinutes, struct tm &out)
{
    time_t shifted = utc + (time_t)utcOffsetMinutes * 60;
    gmtime_r(&shifted, &out);
}

// Inverse of utcToLocalTm() - interprets `local` as wall-clock time at `utcOffsetMinutes` and
// returns the equivalent UTC time_t.
time_t localTmToUtc(struct tm local, int utcOffsetMinutes)
{
    return mktime(&local) - (time_t)utcOffsetMinutes * 60;
}

// Whether `nowUTC` falls outside the device's configured working-day window
// (daytimeStartsAtH/daytimeEndsAtH, in local time - see utcOffsetMinutes) - used only by
// computeSleepSeconds() to decide whether to sleep straight through rather than waking every
// cameraIntervalS. This is a fixed clock-hour schedule (when a technician/animal/etc. is likely
// to be around), not actual daylight - see isNightForExposure() for that. Returns false - i.e.
// "assume within hours" - if the clock was never synced, same as computeSleepSeconds() falling
// back to its normal behaviour in that case.
bool isOutsideWorkingHours(time_t nowUTC, const DeviceConfig &config)
{
    struct tm local;
    utcToLocalTm(nowUTC, config.utcOffsetMinutes, local);
    return (local.tm_hour >= config.daytimeEndsAtH) || (local.tm_hour < config.daytimeStartsAtH);
}

// Decides how long to deep-sleep for, in seconds. Normally just config.cameraIntervalS, but
// when sleep_during_night is enabled and it's currently outside the working-day window, wakes
// only once an hour - on the local hour (22:00, 23:00, ...) - instead of every cameraIntervalS,
// so the unit still checks in through the night (telemetry/config/OTA, plus the usual capture)
// without running at the full daytime rate. See NIGHT_CHECKIN_MIN_SLEEP_S.
uint32_t computeSleepSeconds(const DeviceConfig &config)
{
    // Floored by battery level - see applyLowBatteryIntervalFloor() - so a low battery still gets
    // captures/telemetry, just less often, rather than running at the configured interval right
    // down to BATTERY_VOLTAGE_LOW.
    //
    // Daytime wake interval: the shorter of cameraIntervalS and autoSyncPeriodS, so a sync period
    // below the photo interval gives sync-only wakes in between (see captureDueNow()) - and cut
    // short to land on the next capture's due time, so photos stay on their own interval rather
    // than whenever a sync wake happens to fall. An autoSyncPeriodS of 0 is ignored.
    //
    // configCheckIntervalS is floored separately, with its own gentler tiers (see
    // applyLowBatteryConfigCheckFloor()), so config checks keep coming at low battery even
    // while captures/syncs are stretched out.
    uint8_t batteryPercent = get_battery_percent(get_battery_voltage());
    uint32_t wakeIntervalS = config.cameraIntervalS;
    if (config.autoSyncPeriodS > 0 && config.autoSyncPeriodS < wakeIntervalS) {
        wakeIntervalS = config.autoSyncPeriodS;
    }
    uint32_t intervalS = applyLowBatteryIntervalFloor(wakeIntervalS, batteryPercent);
    uint32_t configCheckS = applyLowBatteryConfigCheckFloor(config.configCheckIntervalS, batteryPercent);
    if (configCheckS > 0 && configCheckS < intervalS) {
        intervalS = configCheckS;   // see DeviceConfig::configCheckIntervalS
    }
    uint32_t untilCaptureS = secondsUntilNextCapture();
    if (untilCaptureS < intervalS) {
        intervalS = untilCaptureS > 0 ? untilCaptureS : 1;
    }

    if (!config.sleepDuringNight) {
        return intervalS;
    }

    struct tm timeinfo;
    if (!localTimeIfSynced(&timeinfo)) {
        // No synced clock to judge the working-day window from - fall back to the regular interval
        return intervalS;
    }

    time_t nowUTC = time(nullptr);
    if (!isOutsideWorkingHours(nowUTC, config)) {
        return intervalS;
    }

    struct tm morningLocal;
    utcToLocalTm(nowUTC, config.utcOffsetMinutes, morningLocal);
    morningLocal.tm_hour = config.daytimeStartsAtH;
    morningLocal.tm_min = 0;
    morningLocal.tm_sec = 0;

    time_t morningUTC = localTmToUtc(morningLocal, config.utcOffsetMinutes);
    if (morningUTC <= nowUTC) {
        morningUTC += 24 * 60 * 60;
    }

    // Next local top-of-hour. If a long wake cycle has left us right up against it, skip to the
    // following hour rather than waking again almost immediately (NIGHT_CHECKIN_MIN_SLEEP_S).
    // mktime() (inside localTmToUtc) normalises tm_hour == 24 to 00:00 the next day.
    struct tm hourLocal;
    utcToLocalTm(nowUTC, config.utcOffsetMinutes, hourLocal);
    hourLocal.tm_min = 0;
    hourLocal.tm_sec = 0;
    hourLocal.tm_hour += 1;
    time_t nextHourUTC = localTmToUtc(hourLocal, config.utcOffsetMinutes);
    while (difftime(nextHourUTC, nowUTC) < (double)NIGHT_CHECKIN_MIN_SLEEP_S) {
        nextHourUTC += 60 * 60;
    }

    // daytimeStartsAtH is itself an hour boundary, so the hourly wakes converge onto it and this
    // becomes the last sleep of the night with no special-casing.
    time_t wakeUTC = (nextHourUTC < morningUTC) ? nextHourUTC : morningUTC;
    uint32_t sleepSeconds = (uint32_t)difftime(wakeUTC, nowUTC);

    struct tm wakeAtLocal;
    utcToLocalTm(wakeUTC, config.utcOffsetMinutes, wakeAtLocal);
    logf("Night mode - sleeping %u seconds until %02d:%02d local (UTC%+d min)",
         sleepSeconds, wakeAtLocal.tm_hour, wakeAtLocal.tm_min, config.utcOffsetMinutes);
    return sleepSeconds;
}

// The effective APN for the cellular fallback: an apn set on the API's Device row (cached into
// config.apn) wins, otherwise the compiled-in CELLULAR_APN from secrets.cpp.
String effectiveApn(const DeviceConfig &config)
{
    return config.apn.length() > 0 ? config.apn : String(CELLULAR_APN);
}

// True if this cycle's chosen uplink is actually up right now - the transport-agnostic
// replacement for the bare `WiFi.status() != WL_CONNECTED` checks the upload functions used to
// do. Returns false when no uplink was established this cycle (g_uplink == UPLINK_NONE).
bool uplinkConnected()
{
    switch (g_uplink) {
        case UPLINK_WIFI: return WiFi.status() == WL_CONNECTED;
        case UPLINK_CELL: return modem.isGprsConnected();
        default:          return false;
    }
}

// Tries to move the modem's AT/data UART up from MODEM_BAUDRATE to the fastest rate in
// MODEM_FAST_BAUDRATES that actually holds up over the wire, backing off to the next slower
// candidate (and eventually back to MODEM_BAUDRATE) if a faster one doesn't. A value the datasheet
// lists as supported is no guarantee this board's wiring/signal integrity handles it cleanly at
// speed, hence verifying each candidate rather than trusting AT+IPR's own OK response.
//
// AT+IPR's change is temporary - the modem reverts to MODEM_BAUDRATE (its AT+IPREX-configured
// boot value) on its own next power-on, per the datasheet - so this is safe to call fresh every
// modemPowerOn() rather than ever touching AT+IPREX permanently: a modem that's ever unreachable
// after a failed attempt here still comes back at the known-good MODEM_BAUDRATE after its next
// PWRKEY pulse/power-on, same as modemPowerOn()'s own existing repower retry.
//
// Every upload this cycle - and any AT chatter, e.g. GPS - benefits once this is done, since they
// all share the same gsmClient/SerialAT link (see uploadPendingImages()/uploadPendingTelemetry()).
void negotiateModemBaud()
{
    for (uint32_t candidate : MODEM_FAST_BAUDRATES) {
        logf("Trying modem UART at %u baud (currently %u)...", candidate, (unsigned)SerialAT.baudRate());
        modem.setBaud(candidate);   // AT+IPR=<candidate> - acknowledged at the OLD baud, takes effect immediately after
        delay(50);                  // let the modem's UART peripheral actually switch over
        SerialAT.updateBaudRate(candidate);

        if (modem.testAT(300)) {
            logf("Modem UART now running at %u baud", candidate);
            g_modemBaud = candidate;
            g_modemBaudSwitchedAtMs = millis();
            return;
        }

        logf("%u baud didn't hold - reverting to %u", candidate, MODEM_BAUDRATE);
        SerialAT.updateBaudRate(MODEM_BAUDRATE);
        modem.testAT(1000);   // re-sync past any bytes garbled by the failed switch before the next candidate (or returning)
    }
    logf("Modem UART staying at default %u baud - no faster rate held up", MODEM_BAUDRATE);
    g_modemBaud = MODEM_BAUDRATE;
}

// Logs the modem's ATI reply once per power cycle. Added 2026-12-03 to compare boards: the same
// SIM registers on esp32 3 at the house but esp32 2's modem reboot-loops, so the modem firmware
// revision and IMEI (for asking the carrier whether it's blocked) are the obvious differences.
// The modem's own reading of its supply (AT+CBC), in mV, or -1 if it didn't answer. Added
// 2026-12-04: esp32 2's reboot loop stops with the radio off and its modem read 3.66-3.68 V
// while the battery read ~4.05 V - this gives esp32 3 (which registers fine) a comparison.
int modemSupplyMv()
{
    modem.sendAT(GF("+CBC"));
    String res;
    if (modem.waitResponse(1000L, res) != 1) {
        return -1;
    }
    int at = res.indexOf("+CBC:");
    if (at < 0) {
        return -1;
    }
    float volts = res.substring(at + 5).toFloat();
    return volts > 0 ? (int)(volts * 1000 + 0.5f) : -1;
}

void logModemIdentityOnce()
{
    if (g_modemIdentityLogged) {
        return;
    }
    // Drain first: the AT+IPR switch just before this leaves its echo and OK sitting in the UART
    // buffer, and getModemInfo() stops at the first OK it sees - so on esp32 3 (2026-12-03) it
    // logged "AT+IPR=460800" instead of the ATI reply. Only counts as logged once the reply has
    // the IMEI in it, so a garbled read is retried at the next modem power-on.
    delay(50);
    while (SerialAT.available()) {
        SerialAT.read();
    }
    String info = modem.getModemInfo();
    info.replace("\r", " ");
    info.replace("\n", " ");
    info.trim();
    if (info.indexOf("IMEI") >= 0) {
        logf("Modem identity (ATI): %s - modem supply %d mV", info.c_str(), modemSupplyMv());
        g_modemIdentityLogged = true;
    } else {
        logf("Modem identity (ATI): unexpected reply, will retry next power-on: %s", info.c_str());
    }
}

// ---- Reboot-loop diagnostics, ported 2026-12-03 from feature/esp32s3-cellular-troubleshooting
// (8f26dec), where they confirmed the SIM7670G reboot loop on both units in Sept 2026: the modem
// resets every ~2 s while its radio is on and it can hear cells, falling back to MODEM_BAUDRATE
// each time. Without these the field log just shows a registration timeout with status=-1/CSQ=99.
// The bench-only band-lock test and factory reset were left on that branch.

// Reads whatever the modem sends for up to ms milliseconds, with CR/LF/non-printables escaped so
// it fits on one log line. Capped - this is for spotting boot URCs (RDY, *ATREADY, +CPIN, SMS DONE,
// PB DONE) or baud-mismatch garbage, not for capturing bulk data.
String readModemRaw(uint32_t ms)
{
    String out;
    uint32_t start = millis();
    while (millis() - start < ms && out.length() < 240) {
        while (SerialAT.available() && out.length() < 240) {
            int c = SerialAT.read();
            if (c == '\r') {
                out += "\\r";
            } else if (c == '\n') {
                out += "\\n";
            } else if (c >= 0x20 && c < 0x7F) {
                out += (char)c;
            } else {
                char hex[5];
                snprintf(hex, sizeof(hex), "\\x%02X", c);
                out += hex;
            }
        }
        delay(5);
    }
    return out;
}

// Logs every answering/silent transition the modem makes over durationMs. A modem stuck in a
// reboot loop shows up as a regular silent -> answering cycle (with boot URCs in between); a
// healthy one stays answering throughout.
int modemWatchForReboots(uint32_t durationMs)
{
    logf("Watching modem for %lus for reboot cycling...", (unsigned long)(durationMs / 1000));
    uint32_t start = millis();
    bool lastUp = true;
    int transitions = 0;
    while (millis() - start < durationMs) {
        String raw = readModemRaw(lastUp ? 100 : 500);
        if (raw.length()) {
            logf("  +%lums modem sent: %s", (unsigned long)(millis() - start), raw.c_str());
        }
        bool up = modem.testAT(300);
        if (up != lastUp) {
            logf("  +%lums modem %s", (unsigned long)(millis() - start), up ? "answering AT again" : "went silent");
            lastUp = up;
            ++transitions;
        }
    }
    logf("Reboot watch done: %d answering/silent transitions in %lus, modem %s at the end",
         transitions, (unsigned long)(durationMs / 1000), lastUp ? "answering" : "silent");
    return transitions;
}

// Sends a raw AT command and returns the modem's reply, escaped. Retried a few times because a
// reboot-looping modem is only up for ~1.5s at a time (2026-09-24 unit 1 log).
String modemQueryRaw(const char *cmd, uint32_t waitMs = 800)
{
    for (int i = 0; i < 4; ++i) {
        readModemRaw(20);
        SerialAT.print(cmd);
        SerialAT.print("\r\n");
        String r = readModemRaw(waitMs);
        if (r.indexOf("OK") >= 0 || r.indexOf("ERROR") >= 0) {
            return r;
        }
        delay(300);
    }
    return "(no response)";
}

// Counts modem boots (QCRDY URCs - the SIM7670G prints one at the end of every boot) over
// durationMs without sending anything, unless holdRadioOff: then AT+CFUN=4 (RF off) is re-sent
// straight after every boot, since it doesn't survive a reset.
int modemCountBoots(uint32_t durationMs, bool holdRadioOff)
{
    const char *marker = "QCRDY";
    size_t matched = 0;
    int boots = 0;
    if (holdRadioOff) {
        SerialAT.print("AT+CFUN=4\r\n");
    }
    uint32_t start = millis();
    while (millis() - start < durationMs) {
        while (SerialAT.available()) {
            char c = (char)SerialAT.read();
            matched = (c == marker[matched]) ? matched + 1 : (c == marker[0] ? 1 : 0);
            if (marker[matched] == '\0') {
                ++boots;
                matched = 0;
                if (holdRadioOff) {
                    delay(50);
                    SerialAT.print("AT+CFUN=4\r\n");
                }
            }
        }
        delay(5);
    }
    return boots;
}

// Run once a reboot loop has been seen. Separates the likely causes:
//  - supply: the modem's own view of VBAT (AT+CBC) sagging - brownout during RF bursts
//  - RF/network-attach phase: boots stop (or slow sharply) with the radio held off (AT+CFUN=4)
//  - baseband/firmware/stored settings: boots continue at the same rate with the radio off
// Also dumps the settings this firmware writes that could persist in modem NV (network mode,
// GNSS enable GPIO direction/level, fixed baud, stored PDP contexts) plus the firmware revision,
// and the operator/serving cell/band it's on - the loop reproduced on a second unit with a
// different SIM (2026-09-24), so what network it's attaching to matters.
void modemRebootLoopProbe()
{
    logLine("Reboot loop probe: modem-side supply, temperature and stored settings...");
    const char *queries[] = {"AT+CBC", "AT+CPMUTEMP", "AT+SIMCOMATI", "AT+CNMP?", "AT+IPREX?",
                             "AT+CGNSSPWR?", "AT+CGDRT?", "AT+CFUN?", "AT+CGDCONT?", "AT+COPS?",
                             "AT+CPSI?", "AT+CNBP?", "AT+CEREG?", "AT+CEER", "AT+CBC"};
    for (const char *q : queries) {
        logf("  %s -> %s", q, modemQueryRaw(q).c_str());
    }

    int baseline = modemCountBoots(20000, false);
    logf("Reboot loop probe: %d boots in 20s, radio left as-is", baseline);
    int radioOff = modemCountBoots(20000, true);
    logf("Reboot loop probe: %d boots in 20s with radio held off (AT+CFUN=4)", radioOff);
    logf("  AT+CBC (after radio-off run) -> %s", modemQueryRaw("AT+CBC").c_str());
    if (baseline >= 3 && radioOff <= baseline / 3) {
        logLine("Reboot loop probe: boots largely STOP with RF off - points at the RF/attach phase (supply sag under TX, or network stack)");
    } else if (baseline >= 3) {
        logLine("Reboot loop probe: boots CONTINUE with RF off - points at baseband/firmware/stored config, not RF current draw");
    } else {
        logLine("Reboot loop probe: loop not active during baseline window - inconclusive");
    }
    modemQueryRaw("AT+CFUN=1");
}

// Called when the modem has stopped responding mid-cycle. Diagnoses the failure pattern seen from
// 2026-09-23 23:47 on unit 1: the modem answers AT at MODEM_BAUDRATE every wake and accepts the
// AT+IPR switch, then every later command fails - consistent with it resetting (back to its
// MODEM_BAUDRATE boot default, since AT+IPR isn't persistent) shortly after the switch. Logs any
// raw bytes waiting, then retries at MODEM_BAUDRATE. If it answers there, it has reset since the
// baud switch: SerialAT stays at MODEM_BAUDRATE so the rest of the cycle can still reach it, and
// (once per cycle) modemWatchForReboots() logs whether it's cycling. Returns true if the modem is
// answering AT when it returns.
bool modemDiagnoseSilence(const char *context)
{
    String raw = readModemRaw(200);
    if (raw.length()) {
        logf("[%s] modem sent at %u baud: %s", context, g_modemBaud, raw.c_str());
    }
    if (modem.testAT(500)) {
        logf("[%s] modem still answering AT at %u baud - not a baud/reset problem", context, g_modemBaud);
        return true;
    }
    if (g_modemBaud == MODEM_BAUDRATE) {
        logf("[%s] modem silent at default %u baud (no baud switch this cycle to blame)", context, MODEM_BAUDRATE);
        return false;
    }

    uint32_t sinceSwitchS = (millis() - g_modemBaudSwitchedAtMs) / 1000;
    SerialAT.updateBaudRate(MODEM_BAUDRATE);
    raw = readModemRaw(300);
    if (raw.length()) {
        logf("[%s] modem sent at %u baud: %s", context, MODEM_BAUDRATE, raw.c_str());
    }
    for (int i = 0; i < 3; ++i) {
        if (modem.testAT(500)) {
            logf("[%s] modem silent at %u but answers at default %u baud - it has RESET since the "
                 "baud switch %lus ago", context, g_modemBaud, MODEM_BAUDRATE, (unsigned long)sinceSwitchS);
            g_modemBaud = MODEM_BAUDRATE;
            if (!g_modemRebootWatchDone) {
                g_modemRebootWatchDone = true;
                if (modemWatchForReboots(30000) >= 6) {
                    if (!g_modemRebootProbeDone) {
                        g_modemRebootProbeDone = true;
                        modemRebootLoopProbe();
                    } else {
                        logLine("Reboot loop still present - probe already ran this power cycle, skipping it");
                    }
                }
            }
            return modem.testAT(500);
        }
    }
    logf("[%s] modem silent at both %u and default %u baud (%lus after baud switch)",
         context, g_modemBaud, MODEM_BAUDRATE, (unsigned long)sinceSwitchS);
    SerialAT.updateBaudRate(g_modemBaud);
    return false;
}


// Looks for a modem that is ALREADY running - one an earlier boot powered on and never got to power
// off, because the ESP32 reset partway through the cycle (crash, reset button, or power lost to
// the ESP32 only). The modem has its own VBAT supply, so an ESP32 reset doesn't touch it, and its
// UART stays at whatever rate negotiateModemBaud() last set (AT+IPR only reverts on the modem's own
// power-off). Seen 2026-12-01 on esp32 3: a reset mid-GPS left the modem running at 460800, the
// next boot talked at 115200, got no answer, re-pulsed PWRKEY (a short pulse doesn't turn a
// running SIM7670G off) and gave up - then WiFi worked and cellular was disabled, so nothing ever
// touched the modem again and it ran (NET/STATUS LEDs lit) for 18+ hours.
//
// Tries MODEM_BAUDRATE then each MODEM_FAST_BAUDRATES rate, sending ESC first at each in case the
// modem was left sitting in a CCHSEND/CIPSEND data prompt (see modemRecoverAtChannel()). Returns
// the rate it answered at, with SerialAT left there, or 0 (SerialAT back at MODEM_BAUDRATE). About
// 1.5 s when nothing answers. Doesn't touch PWRKEY.
uint32_t modemFindRunning()
{
    SerialAT.begin(MODEM_BAUDRATE, SERIAL_8N1, MODEM_RX_PIN, MODEM_TX_PIN);

    uint32_t rates[1 + sizeof(MODEM_FAST_BAUDRATES) / sizeof(MODEM_FAST_BAUDRATES[0])];
    size_t n = 0;
    rates[n++] = MODEM_BAUDRATE;
    for (uint32_t r : MODEM_FAST_BAUDRATES) {
        rates[n++] = r;
    }

    for (size_t i = 0; i < n; ++i) {
        SerialAT.updateBaudRate(rates[i]);
        SerialAT.write((uint8_t)0x1B);
        SerialAT.flush();
        delay(50);
        while (SerialAT.available()) {
            SerialAT.read();
        }
        if (modem.testAT(500)) {
            return rates[i];
        }
    }
    SerialAT.updateBaudRate(MODEM_BAUDRATE);
    return 0;
}

// Brings the modem chip up over SerialAT and waits for it to answer AT. Idempotent - the
// PWRKEY pulse only happens on the first call of a wake cycle (tracked by g_modemPoweredOn), so
// GPS (updateGeoLocationIfDue) and the cellular uplink (cellularConnect) can both call it.
// Returns false if the modem never responds within GEO_FIX_TIMEOUT_MS. Callers must arrange for
// modemPowerOff() to run before deep sleep (runWakeCycle() does this centrally).
bool modemPowerOn()
{
    if (g_modemPoweredOn) {
        return true;
    }

    // Reuse a modem that's already up (see modemFindRunning()) instead of pulsing PWRKEY at it
    // and waiting out GEO_FIX_TIMEOUT_MS for an answer at the wrong baud rate.
    uint32_t runningAt = modemFindRunning();
    if (runningAt != 0) {
        logf("Modem was already running (left on by an earlier boot) at %u baud - reusing it", runningAt);
        g_modemPowerOnAttempted = true;
        negotiateModemBaud();
        logModemIdentityOnce();
        g_modemPoweredOn = true;
        return true;
    }

    pinMode(BOARD_PWRKEY_PIN, OUTPUT);
    digitalWrite(BOARD_PWRKEY_PIN, LOW);
    delay(100);
    digitalWrite(BOARD_PWRKEY_PIN, HIGH);
    delay(MODEM_POWERON_PULSE_WIDTH_MS);
    digitalWrite(BOARD_PWRKEY_PIN, LOW);

    // Set as soon as PWRKEY has actually been pulsed, not after AT succeeds - modemPowerOff() needs
    // to know a power-on was attempted even when the modem below never answers, so it can force the
    // chip off via a hardware PWRKEY hold instead of silently leaving it running (see modemPowerOff()).
    g_modemPowerOnAttempted = true;

    uint32_t start = millis();
    int retry = 0;
    while (!modem.testAT(1000)) {
        if (millis() - start > GEO_FIX_TIMEOUT_MS) {
            logLine("Modem never responded to AT - giving up on the modem this cycle");
            return false;
        }
        if (++retry > GEO_MODEM_BOOT_RETRIES) {
            logLine("Modem not responding yet - re-pulsing PWRKEY");
            digitalWrite(BOARD_PWRKEY_PIN, LOW);
            delay(100);
            digitalWrite(BOARD_PWRKEY_PIN, HIGH);
            delay(MODEM_POWERON_PULSE_WIDTH_MS);
            digitalWrite(BOARD_PWRKEY_PIN, LOW);
            retry = 0;
        }
    }

    negotiateModemBaud();
    logModemIdentityOnce();

    g_modemPoweredOn = true;
    return true;
}

// A stalled upload can leave the modem sitting in a CIPSEND/CCHSEND data prompt: TinyGsm gives up
// waiting for the '>' prompt, but the modem sends the prompt late anyway and waits for the payload
// bytes - so every command sent after that (NETCLOSE, CPOF) is swallowed as socket payload instead
// of being run. Seen in the field 2026-09-21: each "AT+CPOF not acknowledged" came right after an
// image upload ending in status 0, preceded by gprsDisconnect()'s full 60s NETCLOSE timeout.
// ESC (0x1B) is SIMCom's documented way to abort a pending send prompt.
bool modemRecoverAtChannel()
{
    if (modem.testAT(500)) {
        return true;
    }
    SerialAT.write((uint8_t)0x1B);
    SerialAT.flush();
    delay(200);
    while (SerialAT.available()) {
        SerialAT.read();
    }
    for (int i = 0; i < 3; ++i) {
        if (modem.testAT(500)) {
            logLine("Modem AT channel recovered after aborting a pending send prompt");
            return true;
        }
    }
    logLine("Modem not answering AT even after aborting any pending send prompt");
    return modemDiagnoseSilence("teardown");
}

// Shuts the GNSS engine down cleanly. Deliberately not modem.disableGPS(): TinyGsm's version drops
// the GNSS power rail (AT+CGSETV on MODEM_GPS_ENABLE_GPIO) *before* sending AT+CGNSSPWR=0, cutting
// power out from under a still-running GNSS engine, and ignores every response with a 1s timeout.
// This does it the other way round - engine off first, rail second - with room for the engine to
// actually wind down.
void modemGpsOff()
{
    modem.sendAT(GF("+CGNSSPWR=0"));
    if (modem.waitResponse(5000L) != 1) {
        logLine("AT+CGNSSPWR=0 not acknowledged - GNSS engine may not have shut down cleanly");
    }
    if (MODEM_GPS_ENABLE_GPIO != -1) {
        modem.sendAT(GF("+CGSETV="), MODEM_GPS_ENABLE_GPIO, GF(",0"));
        modem.waitResponse(2000L);
        modem.sendAT(GF("+CGDRT="), MODEM_GPS_ENABLE_GPIO, GF(",0"));
        modem.waitResponse(2000L);
    }
}

// True once the modem has stopped answering AT for a couple of consecutive polls within
// timeoutMs - i.e. it has actually powered down, rather than just not having acked a command.
bool modemStoppedAnswering(uint32_t timeoutMs)
{
    uint32_t start = millis();
    int misses = 0;
    while (millis() - start < timeoutMs) {
        if (modem.testAT(500)) {
            misses = 0;
            delay(500);
        } else if (++misses >= 2) {
            return true;
        }
    }
    return false;
}

// Hardware power-off: PWRKEY held >= 2.5s (Toff, SIM7672X hardware design guide s3.2.2/Table 13).
// PWRKEY is a TOGGLE, not an "off" line - the same hold powers an OFF module back on (power-on
// only needs >= Ton; a longer hold doesn't stop it booting). Only call it when the modem is
// believed to be running.
void modemPwrkeyHold()
{
    pinMode(BOARD_PWRKEY_PIN, OUTPUT);
    digitalWrite(BOARD_PWRKEY_PIN, HIGH);   // inverted drive, same as modemPowerOn()'s pulse
    delay(MODEM_POWEROFF_PULSE_WIDTH_MS);
    digitalWrite(BOARD_PWRKEY_PIN, LOW);
    delay(500);
}

// AT+CPOF, then confirms the modem actually stopped answering - CPOF's OK is treated as a hint
// only (it can arrive late or not at all on a modem that did power down). Falls back to a PWRKEY
// hold only if the modem is demonstrably still answering, then re-checks.
void modemCpofVerified()
{
    uint32_t start = millis();
    modem.sendAT(GF("+CPOF"));
    bool acked = modem.waitResponse(10000L) == 1;
    g_modemCpofAckMs = millis() - start;
    start = millis();
    bool silent = modemStoppedAnswering(10000);
    g_modemCpofSilentMs = millis() - start;
    if (silent) {
        if (!acked) {
            logLine("AT+CPOF not acknowledged, but modem has stopped answering AT - treating it as powered down");
        }
        return;
    }
    logLine("Modem still answering AT after AT+CPOF - forcing it off via PWRKEY hold");
    modemPwrkeyHold();
    if (!modemStoppedAnswering(5000)) {
        logLine("WARNING: modem still answering AT after PWRKEY hold - it will stay powered through sleep");
    }
}

// Powers the modem chip fully down - AT+CPOF when the AT channel works, PWRKEY hold otherwise (see
// the comments inside for when each is safe). Must run on every path that called modemPowerOn(),
// including one that never got an AT response at all, or the modem keeps draining the battery
// through deep sleep.
void modemPowerOff()
{
    if (!g_modemPowerOnAttempted) {
        return;
    }

    // Reachable at the rate we were using, or - if not - at another rate (the modem may have
    // rebooted back to MODEM_BAUDRATE after the baud switch, or never left a faster one).
    bool reachable = (g_modemPoweredOn && modemRecoverAtChannel()) || modemFindRunning() != 0;
    if (reachable) {
        modemCpofVerified();
    } else {
        // AT channel is dead at every rate: either the modem never answered AT this cycle, or it
        // did and then wedged. We pulsed it on this cycle and haven't been able to send CPOF, so
        // it's most likely still running - hold PWRKEY, the only power-off path that doesn't
        // depend on the AT channel. Can't verify the result: a dead AT channel reads the same
        // whether the modem is off or hung.
        logf("%s - forcing modem off via PWRKEY hold (unverifiable)",
             g_modemPoweredOn ? "Modem stopped answering AT" : "Modem never came up");
        modemPwrkeyHold();
    }

    g_modemPoweredOn = false;
    g_modemPowerOnAttempted = false;
    g_modemBaud = MODEM_BAUDRATE;
    g_modemRebootWatchDone = false;
}

// After any reset other than a deep-sleep wake, turns off a modem an earlier boot left running
// (see modemFindRunning()) - regardless of whether this boot will use cellular or GPS, since with
// WiFi working or cellular disabled nothing else would ever power it down. Only acts if the modem
// actually answers AT: silence means off (the usual case after a real power-on) or hung, and a
// PWRKEY hold on an off modem would switch it ON (see modemPwrkeyHold()), so silence is left alone.
void powerOffModemLeftRunning()
{
    if (esp_reset_reason() == ESP_RST_DEEPSLEEP) {
        return;
    }
    uint32_t runningAt = modemFindRunning();
    if (runningAt == 0) {
        return;
    }
    logf("Modem left running by an earlier boot (answering at %u baud) - powering it off", runningAt);
    modemCpofVerified();
    SerialAT.updateBaudRate(MODEM_BAUDRATE);
}

// Brings up an LTE data connection on the modem, for use when WiFi association has failed. Locks
// to LTE so the link can never drop to 2G/3G (the SIM7670G is LTE-only hardware anyway, but the
// A7670/SIM7600 variants this repo can also build for are not, and 3G is retired in NZ). Returns
// true only once a PDP context is actually active. Bounded by CELLULAR_NET_TIMEOUT_MS on the
// network-attach wait.
bool cellularConnectAttempt(const DeviceConfig &config);

// cellularConnectAttempt() behind a backoff: repeated failures (no SIM, no coverage, modem not
// answering) space further attempts out instead of paying the ~70 s registration timeout on
// every wake. Photos and local telemetry carry on regardless - they just queue.
bool cellularConnect(const DeviceConfig &config)
{
#if CELLULAR_UPLINK_ENABLED
    time_t now = time(nullptr);
    if (cellRetryNotBeforeUtc != 0) {
        if (now < cellRetryNotBeforeUtc && cellRetryNotBeforeUtc - now <= CELLULAR_BACKOFF_MAX_S) {
            logf("Skipping cellular - backed off after %d failed connects, next try in %ld s",
                 cellConsecutiveFailures, (long)(cellRetryNotBeforeUtc - now));
            return false;
        }
        // Due again (or the clock jumped, making the stored time meaningless) - try.
    }
#endif
    bool ok = cellularConnectAttempt(config);
#if CELLULAR_UPLINK_ENABLED
    if (ok) {
        if (cellConsecutiveFailures >= CELLULAR_BACKOFF_THRESHOLD) {
            logf("Cellular back after %d failed connects - backoff cleared", cellConsecutiveFailures);
        }
        cellConsecutiveFailures = 0;
        cellRetryNotBeforeUtc = 0;
    } else {
        cellConsecutiveFailures++;
        if (cellConsecutiveFailures >= CELLULAR_BACKOFF_THRESHOLD) {
            int doublings = std::min(cellConsecutiveFailures - CELLULAR_BACKOFF_THRESHOLD, 8);
            uint32_t backoffS = std::min((uint32_t)CELLULAR_BACKOFF_BASE_S << doublings, (uint32_t)CELLULAR_BACKOFF_MAX_S);
            cellRetryNotBeforeUtc = time(nullptr) + backoffS;
            logf("Cellular failed %d times in a row - not trying again for %u s", cellConsecutiveFailures, backoffS);
        }
    }
#endif
    return ok;
}

bool cellularConnectAttempt(const DeviceConfig &config)
{
#if !CELLULAR_UPLINK_ENABLED
    // See CELLULAR_UPLINK_ENABLED. Every other cellular modem call (uplinkConnected(),
    // gprsDisconnect(), the gsmClient in ApiConnection) is already gated on g_uplink == UPLINK_CELL,
    // which never gets set if this returns false - so this one early-out covers all of them.
    logLine("WiFi unavailable - cellular uplink disabled (CELLULAR_UPLINK_ENABLED=0), continuing offline");
    return false;
#endif
    logLine("WiFi unavailable or disabled - bringing up cellular (LTE) uplink...");

    // Drop the failed WiFi association - no point holding the radio on while cellular runs.
    WiFi.disconnect(true);
    WiFi.mode(WIFI_OFF);

    if (!modemPowerOn()) {
        return false;
    }

    // SIM check before modem.init(), which waits ~10 s on a missing SIM and then carries on into
    // the full CELLULAR_NET_TIMEOUT_MS registration wait regardless. A present SIM answers READY
    // within about a second of power-on.
    SimStatus sim = modem.getSimStatus(CELLULAR_SIM_CHECK_TIMEOUT_MS);
    if (sim != SIM_READY) {
        logf("No usable SIM (%s) - staying offline this cycle",
             sim == SIM_LOCKED ? "locked - needs a PIN/PUK" : "not inserted or not ready");
        return false;   // runWakeCycle() powers the modem down as usual
    }
    modem.init();

    // Lock to LTE-only. Best-effort via raw AT (the SIM7670G's Qualcomm firmware may not
    // implement +CNMP) - the module has no 2G/3G radio to fall back to regardless.
    SerialAT.println("AT+CNMP=38");
    delay(500);
#if defined(LILYGO_A7670X_S3_STAN) || defined(LILYGO_SIM7600X_S3_STAN)
    // These modems (ASR-based) *do* have 2G/3G radios and the library exposes the setter.
    modem.setNetworkMode(MODEM_NETWORK_LTE);
#endif

    logLine("Waiting for LTE network registration...");
    if (!modem.waitForNetwork(CELLULAR_NET_TIMEOUT_MS)) {
        modemDiagnoseSilence("LTE registration timeout");
        // getRegistrationStatus()/getSignalQuality() are also just AT queries, so they're safe to
        // ask even though attach failed - this is the only place that logs *why* it failed (vs.
        // just "it did"), which matters for telling a real signal blackout (REG_SEARCHING, low
        // CSQ) apart from a SIM/network-side reject (REG_DENIED) or a modem that's otherwise
        // healthy but not attaching for some other reason (decent CSQ, status stuck at
        // REG_SEARCHING/REG_UNKNOWN throughout).
        logf("No LTE network within timeout - registration status=%d (0=unregistered 2=searching "
             "3=denied 4=unknown 6=SMS-only), CSQ=%d (0-31, 99=unknown) - staying offline this cycle",
             (int)modem.getRegistrationStatus(), modem.getSignalQuality());
        return false;
    }
    // Supply read here too: the radio is on and has just transmitted, which is when esp32 2's
    // modem reboots (see modemSupplyMv()).
    logf("LTE registered, signal quality (CSQ): %d, modem supply %d mV", modem.getSignalQuality(), modemSupplyMv());

    String apn = effectiveApn(config);
    logf("Connecting GPRS/PDP context, APN: %s", apn.c_str());
    if (!modem.gprsConnect(apn.c_str(), CELLULAR_APN_USER, CELLULAR_APN_PASS)) {
        logLine("gprsConnect() failed");
        return false;
    }
    if (!modem.isGprsConnected()) {
        logLine("PDP context did not come up");
        return false;
    }
    logf("Cellular uplink up, IP: %s", modem.getLocalIP().c_str());
    return true;
}

// Days-from-civil (Howard Hinnant's algorithm) - turns a UTC calendar date into epoch seconds
// without depending on timegm() (not in ESP-IDF's newlib) or the process TZ (mktime()).
// int64_t rather than time_t (32-bit here) - unsynced raw clocks can name files with dates back
// to 1901, and the caller adds an offset that only fits in 64 bits (see onClockSyncedThisWake()).
int64_t utcCivilToEpoch(int year, int month, int day, int hour, int minute, int second)
{
    int y = year - (month <= 2 ? 1 : 0);
    int era = (y >= 0 ? y : y - 399) / 400;
    int yoe = y - era * 400;
    int doy = (153 * (month + (month > 2 ? -3 : 9)) + 2) / 5 + day - 1;
    int doe = yoe * 365 + yoe / 4 - yoe / 100 + doy;
    long epochDays = (long)era * 146097 + doe - 719468;
    return (int64_t)epochDays * 86400 + hour * 3600 + minute * 60 + second;
}

// Sets the system clock to `utc` and logs it, tagged with where the time came from.
void setSystemClockUtc(time_t utc, const char *source)
{
    struct timeval tv = { .tv_sec = utc, .tv_usec = 0 };
    settimeofday(&tv, nullptr);
    noteClockSetFromSource(source);

    struct tm check;
    gmtime_r(&utc, &check);
    logf("Time synced over %s: %04d-%02d-%02d %02d:%02d:%02d UTC", source,
         check.tm_year + 1900, check.tm_mon + 1, check.tm_mday,
         check.tm_hour, check.tm_min, check.tm_sec);
}

// See wakeClockAnchorMs. Called at the top of runWakeCycle(), before any sync attempt.
void noteWakeClockAnchor()
{
    struct timeval tv;
    gettimeofday(&tv, nullptr);
    wakeClockAnchorMs = (int64_t)tv.tv_sec * 1000 + tv.tv_usec / 1000;
    wakeMillisAnchor = millis();
    wakeClockUnsynced = tv.tv_sec < CLOCK_PLAUSIBLE_AFTER_EPOCH;
    wakeClockWasSet = !wakeClockUnsynced;
    clockDriftLoggedThisWake = false;
}

// Call right after the clock has been set from an outside source (NTP, cellular, GPS or the setup
// AP's phone button). If it was
// already set when this wake started, logs how far it had drifted - the raw reading is
// reconstructed from the wake-start anchor the same way onClockSyncedThisWake() does it - and, if
// the previous set is on record, the drift rate over the time between the two. The rate covers
// awake time as well as deep sleep, so it's the real-world figure for this duty cycle. Cellular,
// GPS and the phone only give whole seconds, so their offsets carry up to about 1 s of error; NTP is good to
// a few ms. A short gap between sets therefore gives a noisy rate - the long gaps are the useful ones.
void noteClockSetFromSource(const char *source)
{
    struct timeval tv;
    gettimeofday(&tv, nullptr);
    int64_t realNowMs = (int64_t)tv.tv_sec * 1000 + tv.tv_usec / 1000;

    if (wakeClockWasSet && !clockDriftLoggedThisWake) {
        clockDriftLoggedThisWake = true;
        int64_t rawNowMs = wakeClockAnchorMs + (int64_t)(uint32_t)(millis() - wakeMillisAnchor);
        int64_t offsetMs = realNowMs - rawNowMs;   // positive = device clock was behind (running slow)
        const char *direction = offsetMs >= 0 ? "behind" : "ahead";
        double offsetS = fabs(offsetMs / 1000.0);

        if (lastClockSetRealMs > 0 && realNowMs > lastClockSetRealMs) {
            double sinceLastS = (realNowMs - lastClockSetRealMs) / 1000.0;
            double ppm = offsetMs * 1000.0 / sinceLastS;
            logf("Clock drift (%s): device clock was %.3f s %s after %.2f h since last set (%+.0f ppm, %+.1f s/day)",
                 source, offsetS, direction, sinceLastS / 3600.0, ppm, ppm * 86400.0 / 1e6);
        } else {
            logf("Clock drift (%s): device clock was %.3f s %s (no previous set on record, so no rate)",
                 source, offsetS, direction);
        }
    }
    lastClockSetRealMs = realNowMs;
}

// If the clock started this wake unsynced and is now set (NTP, cellular or GPS - doesn't matter
// which), works out this session's "real - raw" offset and saves it alongside the session's
// unsynced images and telemetry for reconcileUnsyncedDir(). The raw clock's current value is
// reconstructed from the wake-start anchor plus millis() elapsed since, since the sync has
// overwritten the clock itself. Persisted rather than kept in RAM so re-filing can carry on over
// later wakes - or after a power loss - without needing the anchor again. Safe to call more than
// once; acts once per wake.
void onClockSyncedThisWake()
{
    if (!wakeClockUnsynced || time(nullptr) < CLOCK_PLAUSIBLE_AFTER_EPOCH) {
        return;
    }
    wakeClockUnsynced = false;

    struct timeval tv;
    gettimeofday(&tv, nullptr);
    int64_t realNowMs = (int64_t)tv.tv_sec * 1000 + tv.tv_usec / 1000;
    int64_t rawNowMs = wakeClockAnchorMs + (int64_t)(uint32_t)(millis() - wakeMillisAnchor);
    // 64-bit throughout: time_t and long are 32-bit on this toolchain, and after some resets the
    // raw clock comes up as a large negative value (field log 2026-11-30: -2143248204 s), putting
    // real - raw past 2^31 - which used to wrap to a nonsense offset (logged as -355681107 s).
    int64_t offsetS = (realNowMs - rawNowMs + 500) / 1000;

    // Whatever happens below, mark the session as synced so the next unsynced power-on starts a
    // fresh one (see updateClockSession()).
    writeClockSession(clockSessionId, tv.tv_sec);

    logf("Clock synced this wake - session %u's raw clock was %lld s behind real time", clockSessionId, (long long)offsetS);

    for (const char *unsyncedRoot : {UNSYNCED_CAMERA_DIR, UNSYNCED_TELEMETRY_DIR}) {
        String sessionDir = String(unsyncedRoot) + "/" + clockSessionDirName(clockSessionId);
        if (!SD.exists(sessionDir)) {
            continue;   // nothing captured unsynced this session
        }
        File file = SD.open(sessionDir + "/" UNSYNCED_OFFSET_FILE, "w");
        if (file) {
            char offsetText[24];
            snprintf(offsetText, sizeof(offsetText), "%lld", (long long)offsetS);
            file.println(offsetText);
            file.close();
            logf("Queued %s for re-filing", sessionDir.c_str());
        } else {
            logf("Failed to write offset file in %s!", sessionDir.c_str());
        }
    }
}

// Telemetry only - rewrites the record's "timestamp" from its raw value to `realTime` while
// copying it to destPath (uploadPendingTelemetry() posts what's inside the file, not the
// filename). A timestamp that's already plausible is left alone - it means the clock got set
// between naming the file and building its JSON, so it's already right.
bool rewriteTelemetryTimestamp(const String &srcPath, const String &destPath, time_t realTime)
{
    File src = SD.open(srcPath, "r");
    if (!src) {
        return false;
    }
    DynamicJsonDocument doc(512);
    DeserializationError err = deserializeJson(doc, src);
    src.close();
    if (err) {
        logf("Failed to parse %s: %s", srcPath.c_str(), err.c_str());
        return false;
    }

    if (parseISO8601Timestamp(doc["timestamp"].as<String>()) < CLOCK_PLAUSIBLE_AFTER_EPOCH) {
        struct tm timeinfo;
        gmtime_r(&realTime, &timeinfo);
        char buf[25];
        strftime(buf, sizeof(buf), "%Y-%m-%dT%H:%M:%SZ", &timeinfo);
        doc["timestamp"] = buf;
    }

    File dest = SD.open(destPath, "w");
    if (!dest) {
        return false;
    }
    serializeJson(doc, dest);
    dest.println();
    dest.close();
    return SD.remove(srcPath);
}

// Re-files everything under any `unsyncedRoot`/session-N that has an UNSYNCED_OFFSET_FILE (see
// onClockSyncedThisWake()) into `destRoot`, renamed to its real capture time (raw + offset) so it
// uploads like anything else - telemetry also gets the timestamp inside it corrected (see
// rewriteTelemetryTimestamp()). Sessions without an offset - power was lost before they ever
// synced - can't be anchored and are left where they are; raw times (and, for images, sequence
// numbers) still give their order and spacing for manual recovery. Spends from `budget` (one per
// file); returns how many files it re-filed.
//
// Accuracy: within a session, spacing comes from the RTC across deep sleep, the same clock that
// keeps time between normal syncs - so expect the same drift (the further a capture is from the
// sync, the more it can be off), not exact times.
int reconcileUnsyncedDir(const char *unsyncedRoot, const char *destRoot, bool isTelemetry, int &budget)
{
    std::vector<String> sessionDirs;
    File root = SD.open(unsyncedRoot);
    if (!root) {
        return 0;
    }
    File entry = root.openNextFile();
    while (entry) {
        String name = fileBaseName(entry.name());
        if (entry.isDirectory() && name.startsWith("session-")) {
            sessionDirs.push_back(String(unsyncedRoot) + "/" + name);
        }
        entry.close();
        entry = root.openNextFile();
    }
    root.close();

    int totalMoved = 0;
    for (const String &sessionDir : sessionDirs) {
        String offsetPath = sessionDir + "/" UNSYNCED_OFFSET_FILE;
        File offsetFile = SD.open(offsetPath, "r");
        if (!offsetFile) {
            continue;   // never synced - nothing to anchor it to
        }
        int64_t offsetS = strtoll(offsetFile.readStringUntil('\n').c_str(), nullptr, 10);   // 64-bit - see onClockSyncedThisWake()
        offsetFile.close();

        std::vector<String> filePaths;
        listFilesRecursive(sessionDir, filePaths);

        int moved = 0;
        int stuck = 0;
        for (const String &filePath : filePaths) {
            if (filePath == offsetPath) {
                continue;
            }
            if (budget <= 0) {
                logf("Re-filed %d unsynced files from %s - batch limit hit, rest continue next wake", moved, sessionDir.c_str());
                return totalMoved + moved;
            }

            // "yyyymmdd-hhmmss" plus "-<sequence>" on images (telemetry has none).
            int year, month, day, hour, minute, second;
            unsigned sequence = 0;
            String leaf = fileBaseName(filePath);
            int dotIdx = leaf.lastIndexOf('.');
            String extension = (dotIdx >= 0) ? leaf.substring(dotIdx) : "";
            if (sscanf(leaf.c_str(), "%4d%2d%2d-%2d%2d%2d-%u", &year, &month, &day, &hour, &minute, &second, &sequence) < 6) {
                logf("Unrecognised unsynced file name %s - leaving in place", filePath.c_str());
                stuck++;
                continue;
            }

            time_t realTime = (time_t)(utcCivilToEpoch(year, month, day, hour, minute, second) + offsetS);
            DatedPath datedPath = datedPathForTime(realTime, sequence);
            String destDir = String(destRoot) + "/" + datedPath.dirPath;
            String destPath = destDir + "/" + datedPath.leafName + extension;

            budget--;
            ensureDirExists(destDir);
            bool ok = !SD.exists(destPath)
                      && (isTelemetry ? rewriteTelemetryTimestamp(filePath, destPath, realTime) : SD.rename(filePath, destPath));
            if (!ok) {
                logf("Failed to move %s to %s - leaving in place", filePath.c_str(), destPath.c_str());
                stuck++;
                continue;
            }
            moved++;
        }

        logf("Re-filed %d unsynced files from %s (offset %lld s)", moved, sessionDir.c_str(), (long long)offsetS);
        totalMoved += moved;
        if (stuck == 0) {
            // Everything's out - drop the offset, then let listFilesRecursive() prune the now-empty
            // bucket directories so the session directory itself can go.
            SD.remove(offsetPath);
            std::vector<String> leftovers;
            listFilesRecursive(sessionDir, leftovers);
            if (leftovers.empty()) {
                SD.rmdir(sessionDir);
            }
        }
    }
    return totalMoved;
}

// Runs reconcileUnsyncedDir() over both images and telemetry, sharing one UNSYNCED_RECONCILE_BATCH
// budget. Telemetry first - it's tiny, and its timestamps are what line the re-dated images up
// against battery/temperature history server-side.
void reconcileUnsyncedCaptures(TelemetryCounts &counts)
{
    if (time(nullptr) < CLOCK_PLAUSIBLE_AFTER_EPOCH) {
        return;
    }
    int budget = UNSYNCED_RECONCILE_BATCH;
    counts.pendingTelemetry += reconcileUnsyncedDir(UNSYNCED_TELEMETRY_DIR, TELEMETRY_DIR, true, budget);
    counts.pendingImages += reconcileUnsyncedDir(UNSYNCED_CAMERA_DIR, CAMERA_DIR, false, budget);
}

// Sets the ESP32 system clock (UTC - the sketch runs GMT_OFFSET_SEC = 0) from the network, for
// the cellular path - the WiFi path's connectWiFiAndSyncTime() gets this from NTP over IP via
// configTime(). Asks the modem to NTP-sync its own RTC first, then reads it back with +CCLK?.
// Returns true if the clock was set to a plausible value.
bool cellularSyncTime()
{
    modem.NTPServerSync("pool.ntp.org", 0);   // best-effort; +CCLK read below is the source of truth

    int year = 0, month = 0, day = 0, hour = 0, minute = 0, second = 0;
    float tz = 0;
    if (!modem.getNetworkTime(&year, &month, &day, &hour, &minute, &second, &tz)) {
        logLine("Modem returned no network time");
        return false;
    }
    if (year < 2024) {
        logf("Modem network time implausible (%04d-%02d-%02d) - not setting clock", year, month, day);
        return false;
    }

    // getNetworkTime() reports the modem's local time plus its tz offset (in quarter-hours);
    // subtracting the tz offset converts local -> UTC.
    time_t utc = utcCivilToEpoch(year, month, day, hour, minute, second)
                 - (time_t)lround(tz * 15 * 60);

    setSystemClockUtc(utc, "cellular");
    return true;
}

// Bumps gpsConsecutiveFailures and, once it reaches GPS_FAILURE_BACKOFF_THRESHOLD, (re)arms the
// backoff for another GPS_FAILURE_BACKOFF_SKIPS due checks. >= rather than == so a unit that's
// still failing after a backoff period elapses and it retries goes straight back into backoff,
// rather than reverting to trying (and failing) every single geoIntervalS forever.
void recordGpsFailure()
{
    ++gpsConsecutiveFailures;
    if (gpsConsecutiveFailures >= GPS_FAILURE_BACKOFF_THRESHOLD) {
        gpsBackoffSkipsRemaining = GPS_FAILURE_BACKOFF_SKIPS;
        logf("GPS failed %d times in a row - backing off for the next %d due checks",
             gpsConsecutiveFailures, GPS_FAILURE_BACKOFF_SKIPS);
    }
}

// Powers on the SIM7670G's modem/GNSS chip (a separate radio from the ESP32's own WiFi, which is
// still what uploads go out over), waits for a GPS fix, and updates
// config.geoLat/geoLon/geoTimeRecorded - but only once config.geoIntervalS has actually elapsed
// since the last fix (or none has ever been recorded). A geoIntervalS of 0 (the default) turns
// these routine fixes off altogether - gpsSyncTime()'s clock recovery is separate and unaffected.
// Persists straight to CONFIG_FILE on
// success, independent of the API-driven config fields (see applyDeviceConfigFromApiResponse) -
// a GPS fix is determined locally and the API has no way to hand one back.
//
// Bounded by GEO_FIX_TIMEOUT_MS throughout, so a unit with poor sky visibility (or none, e.g.
// deployed indoors during testing) can't block a whole wake cycle indefinitely - it just keeps
// the last known position and tries again next time this interval elapses. A run of
// GPS_FAILURE_BACKOFF_THRESHOLD consecutive failures (recordGpsFailure()) instead backs off for
// GPS_FAILURE_BACKOFF_SKIPS due checks, so a unit with no sky visibility at all stops repeatedly
// paying the modem power-on + GEO_FIX_TIMEOUT_MS cost every single geoIntervalS.
void updateGeoLocationIfDue(DeviceConfig &config)
{
    time_t now = time(nullptr);
    time_t lastFix = parseISO8601Timestamp(config.geoTimeRecorded);
    if (config.geoIntervalS == 0 || lastFix != 0 && now >= lastFix && (uint32_t)(now - lastFix) < config.geoIntervalS) {
        return;   // not due yet
    }

    if (gpsBackoffSkipsRemaining > 0) {
        --gpsBackoffSkipsRemaining;
        logf("Skipping GPS fix - backed off after %d consecutive failures (%d attempts left before retry)",
             gpsConsecutiveFailures, gpsBackoffSkipsRemaining);
        return;
    }

    logLine("Checking GPS position...");
    if (!modemPowerOn()) {
        recordGpsFailure();
        return;   // modem not responding - modemPowerOn() already logged it
    }
    uint32_t start = millis();

    bool gpsEnabled = false;
    while (millis() - start < GEO_FIX_TIMEOUT_MS) {
        if (modem.enableGPS(MODEM_GPS_ENABLE_GPIO, MODEM_GPS_ENABLE_LEVEL)) {
            gpsEnabled = true;
            break;
        }
        delay(500);
    }

    bool haveFix = false;
    GPSInfo info;
    if (gpsEnabled) {
        while (millis() - start < GEO_FIX_TIMEOUT_MS) {
            if (modem.getGPS_Ex(info)) {
                haveFix = true;

                // logf()'s first argument is a printf format string, not a value to print - each
                // of these used to pass a bare number (e.g. logf(info.isFix)) with nothing to
                // format it, which is why every one of these came out blank in the log: with no
                // %-specifier in "the format string" (actually just info.isFix's numeric value
                // reinterpreted as a pointer), there's no text to print at all.
                logf("GPS fix: mode=%u lat=%.6f lon=%.6f speed=%.2f alt=%.2f course=%.2f",
                     info.isFix, info.latitude, info.longitude, info.speed, info.altitude, info.course);
                logf("GPS satellites: gps=%u beidou=%u glonass=%u galileo=%u",
                     info.gps_satellite_num, info.beidou_satellite_num, info.glonass_satellite_num, info.galileo_satellite_num);
                logf("GPS fix time: %04u-%02u-%02u %02u:%02u:%02u UTC",
                     info.year, info.month, info.day, info.hour, info.minute, info.second);
                logf("GPS precision: PDOP=%.2f HDOP=%.2f VDOP=%.2f", info.PDOP, info.HDOP, info.VDOP);
                logf("GPS raw +CGNSSINFO: %s", modem.getGPSraw().c_str());

                break;
            }
            delay(2000);
        }
    } else {
        logLine("Failed to enable GPS - giving up on this cycle's GPS fix");
        modemDiagnoseSilence("GPS enable");
    }

    if (haveFix) {
        // NOT converted from ddmm.mmmmmm here, despite what an earlier version of this function
        // (and TinyGsmClientSIM7672.h's own source comments) assumed - real hardware output
        // confirms this modem's +CGNSSINFO already reports plain decimal degrees. A longitude
        // of 174.900441 is the giveaway: as ddmm.mmmmmm that would mean 90.0441 minutes, which
        // isn't valid (minutes only go up to 59.999...). Converting it anyway is exactly what
        // produced the garbage -0.685311/2.248342 previously logged.
        config.geoLat = info.latitude;
        config.geoLon = info.longitude;
        config.geoTimeRecorded = getISO8601Timestamp();
        writeDeviceConfig(config);
        logf("GPS fix recorded: %.6f, %.6f", config.geoLat, config.geoLon);
        gpsConsecutiveFailures = 0;
        gpsBackoffSkipsRemaining = 0;
    } else {
        if (gpsEnabled) {
            logLine("No GPS fix within timeout - keeping last known location");
            modemDiagnoseSilence("GPS no fix");
        }
        recordGpsFailure();
    }

    // Leave the modem powered on - the cellular uplink (if WiFi failed) still needs it, and
    // runWakeCycle() powers it down centrally at the end of the cycle via modemPowerOff().
    modemGpsOff();
}

// Last-resort clock recovery for when WiFi and cellular have both failed and the clock has never
// been set (or was lost to a power interruption): takes a GNSS fix and sets the system clock from
// its UTC date/time. Powers the modem on itself (idempotent - already on if cellularConnect() ran
// first; runWakeCycle() powers it down at the end of the cycle), bounded by GEO_FIX_TIMEOUT_MS.
//
// A no-op if the clock already looks valid. Has its own failure backoff (see
// GPS_CLOCK_FAILURE_BACKOFF_THRESHOLD) separate from the location one, so a unit that's backed off
// from routine position fixes can still recover its clock, without paying a full fix timeout every
// single wake if it truly has no sky view.
//
// A successful fix also records the position and its timestamp - the same fix updateGeoLocationIfDue()
// would take later this cycle - so that call sees it as fresh and doesn't power the GNSS up again.
// Deliberately does NOT touch LAST_SYNC_FILE: that gates needsSync, and a GPS-only clock says
// nothing about the uplink or the backlog. Returns true if the clock was set.
bool gpsSyncTime(DeviceConfig &config)
{
    if (time(nullptr) >= CLOCK_PLAUSIBLE_AFTER_EPOCH) {
        return false;   // clock is fine - nothing to recover
    }

    if (gpsClockBackoffSkipsRemaining > 0) {
        --gpsClockBackoffSkipsRemaining;
        logf("Skipping GPS clock sync - backed off after %d consecutive failures (%d attempts left before retry)",
             gpsClockConsecutiveFailures, gpsClockBackoffSkipsRemaining);
        return false;
    }

    logLine("No clock and no uplink - trying to set the clock from GPS...");
    bool ok = false;
    if (modemPowerOn()) {
        uint32_t start = millis();
        bool gpsEnabled = false;
        while (millis() - start < GEO_FIX_TIMEOUT_MS) {
            if (modem.enableGPS(MODEM_GPS_ENABLE_GPIO, MODEM_GPS_ENABLE_LEVEL)) {
                gpsEnabled = true;
                break;
            }
            delay(500);
        }

        GPSInfo info;
        while (gpsEnabled && millis() - start < GEO_FIX_TIMEOUT_MS) {
            if (modem.getGPS_Ex(info)) {
                if (info.year >= 2024) {
                    time_t utc = utcCivilToEpoch(info.year, info.month, info.day,
                                                 info.hour, info.minute, info.second);
                    setSystemClockUtc(utc, "GPS");
                    config.geoLat = info.latitude;
                    config.geoLon = info.longitude;
                    config.geoTimeRecorded = getISO8601Timestamp();
                    writeDeviceConfig(config);
                    logf("GPS fix recorded: %.6f, %.6f", config.geoLat, config.geoLon);
                    gpsConsecutiveFailures = 0;
                    gpsBackoffSkipsRemaining = 0;
                    ok = true;
                } else {
                    logf("GPS time implausible (%04u-%02u-%02u) - not setting clock",
                         info.year, info.month, info.day);
                }
                break;
            }
            delay(2000);
        }
        if (gpsEnabled) {
            modemGpsOff();
        } else {
            logLine("Failed to enable GPS for clock sync");
            modemDiagnoseSilence("GPS clock enable");
        }
    }

    if (ok) {
        gpsClockConsecutiveFailures = 0;
        gpsClockBackoffSkipsRemaining = 0;
    } else {
        logLine("GPS clock sync failed");
        ++gpsClockConsecutiveFailures;
        if (gpsClockConsecutiveFailures >= GPS_CLOCK_FAILURE_BACKOFF_THRESHOLD) {
            gpsClockBackoffSkipsRemaining = GPS_CLOCK_FAILURE_BACKOFF_SKIPS;
            logf("GPS clock sync failed %d times in a row - backing off for the next %d cycles",
                 gpsClockConsecutiveFailures, GPS_CLOCK_FAILURE_BACKOFF_SKIPS);
        }
    }
    return ok;
}

void setup()
{
    Serial.begin(115200);

    Serial.println();

    // Warnings/errors only (see fileLogVprintf()'s comment) - keeps this to the diagnostic
    // messages worth persisting rather than every library's routine INFO/DEBUG chatter.
    esp_log_level_set("*", ESP_LOG_WARN);
    esp_log_set_vprintf(fileLogVprintf);

    //Increment boot number and print it every reboot
    ++bootCount;
    logLine("Boot number: " + String(bootCount));

    // Before anything that could put the board to sleep (the battery check below): the IR board
    // keeps its outputs through an ESP32 reset, so a crash or brownout mid-photo leaves the LEDs
    // lit until begin() switches them off.
    Wire.begin(BOARD_SDA_PIN, BOARD_SCL_PIN);
    irDriver.begin(Wire);


#ifdef ENABLE_BATTERY_MON
    int tryCount = 4;
    while (tryCount--) {
        if (get_battery_voltage() < (BATTERY_VOLTAGE_LOW + 100)) {
            set_device_to_sleep();
        } else {
            logLine("Battery voltage is normal");
        }
        delay(500);
    }
#endif

    // See setupApEligibleThisBoot / maybeRunSetupApWindow() - the window itself now opens near
    // the top of runWakeCycle(), ahead of this boot's sync attempts.
    armSetupApWindows();
    setupApEligibleThisBoot = setupApWindowsLeft > 0;

    runWakeCycle();

    // See DeviceConfig::resetSetupApAttempts's comment - runWakeCycle() above is what actually
    // pulls this from the API (via applyDeviceConfigFromApiResponse()), so by this point
    // deviceConfig reflects whatever the API said on this boot's check-in. Cleared back to false
    // and persisted immediately so it only fires once even if the API leaves its copy set.
    if (deviceConfig.resetSetupApAttempts) {
        SD.remove(SETUP_AP_ATTEMPTS_FILE);
        logLine("Setup AP attempt budget reset via API flag");
        deviceConfig.resetSetupApAttempts = false;
        writeDeviceConfig(deviceConfig);
    }
}

// Decides, once per boot, whether this power cycle gets setup-AP windows. A deliberate reset -
// battery connected, the reset button, a USB flash - arms SETUP_AP_MAX_BOOT_COUNT of them (one per
// boot, across the next few deep-sleep wakes). Deep-sleep wakes keep whatever is left. Anything
// else (a crash, watchdog, brownout, or the esp_restart() after an OTA update) gets none: nobody
// is standing there, and the boards are out in the field.
//
// Kept in RTC memory rather than worked out from the clock (e.g. "installer closed it at T"): on a
// new install the clock is often not set yet - setting it is one of the things the page is for -
// and RTC memory is scoped to exactly the right thing, this power cycle. The "/close" button on the
// page zeroes it, so an installer who's finished doesn't sit through the remaining windows, and the
// next power cycle arms them again as normal.
//
// Reset reasons are matched by exclusion so an unrecognised one (e.g. a USB-JTAG chip reset after
// flashing, which this IDF version may report as UNKNOWN) still counts as deliberate.
void armSetupApWindows()
{
    esp_reset_reason_t reason = esp_reset_reason();
    switch (reason) {
    case ESP_RST_DEEPSLEEP:
        return;
    case ESP_RST_SW:
    case ESP_RST_PANIC:
    case ESP_RST_INT_WDT:
    case ESP_RST_TASK_WDT:
    case ESP_RST_WDT:
    case ESP_RST_BROWNOUT:
        if (setupApWindowsLeft > 0) {
            setupApWindowsLeft = 0;
        }
        return;
    default:
        setupApWindowsLeft = SETUP_AP_MAX_BOOT_COUNT;
        logf("Deliberate reset (%s) - setup AP window opens on the next %d boots (or until closed from its page)",
             resetReasonName(reason), SETUP_AP_MAX_BOOT_COUNT);
        return;
    }
}

// Fresh install only (see SETUP_AP_MAX_BOOT_COUNT/runSetupApWindow()) - gives an installer a
// window to confirm the camera's working, right there in the field, with no cellular/internet
// WiFi needed for it. Gated on both bootCount AND the SD-backed attempt count (see
// SETUP_AP_ATTEMPTS_FILE) - bootCount alone would let a crash inside this exact window re-arm
// itself forever if it wipes RTC memory on the way down.
//
// Called near the top of runWakeCycle(), *before* any WiFi/cellular/GPS sync attempt, rather than
// after the whole wake cycle as it used to be: the installer gets the page straight away instead
// of waiting out WiFi + LTE + GPS timeouts first (minutes, on a unit with no reach), and whatever
// they set on it applies to this same boot - a phone-set clock makes gpsSyncTime() a no-op, and a
// saved WiFi network is what connectWiFiAndSyncTime() tries next.
//
// Brings the camera up here and leaves it up for runWakeCycle()'s capture, rather than
// deinit/re-init around the window: on these 2MB-PSRAM boards QSXGA's two JPEG frame buffers
// (~960KB each) take nearly all of PSRAM, and only fit as one big contiguous run. Re-initialising
// after the AP window - with the WebServer/WiFi/String allocations it left scattered through PSRAM
// - failed outright in the field ("cam_dma_config: frame buffer malloc failed", camera init error
// 0xffffffff, no capture that boot). One init per boot is what the pre-reorder flow always did.
// Cost: on these boots the night-exposure xclk choice (see wantNightLongExposure()) is made
// before this boot's sync rather than after - only matters on a setup boot at night, with no clock.
//
// A resetSetupApAttempts flag from the API (see setup()) is only seen at upload time, i.e. after
// this has already been decided for the boot - so it takes effect from the next eligible boot.
//
// Also opens for a remote request from the website (see setupApRequestPending) - one window, on
// the wake after the request arrived, regardless of reset reason. It doesn't use up any of this
// power cycle's deliberate-reset windows, and is still subject to the crashed-window count below.
void maybeRunSetupApWindow()
{
    uint32_t remoteRequestId = setupApRequestPending;
    if (!setupApEligibleThisBoot && remoteRequestId == 0) {
        return;
    }
    // Used up whether or not it opens (e.g. skipped for crashing below) - loop()'s short sleep
    // between setup boots stops once this reaches 0. "/close" zeroes it.
    if (setupApEligibleThisBoot && setupApWindowsLeft > 0) {
        setupApWindowsLeft--;
    }
    setupApEligibleThisBoot = false;
    if (remoteRequestId != 0) {
        // Done with before the window opens - see setupApRequestFinished. setupApAckOpened is
        // only set once it's actually about to open, below.
        logf("Opening setup AP window for remote request %u", (unsigned)remoteRequestId);
        setupApRequestPending = 0;
        setupApRequestFinished = remoteRequestId;
        setupApAckPending = remoteRequestId;
        setupApAckOpened = false;
    }

    int attempts = readSetupApAttempts();
    esp_reset_reason_t resetReason = esp_reset_reason();
    if (attempts > 0 && (resetReason == ESP_RST_POWERON || resetReason == ESP_RST_EXT)) {
        logf("Deliberate reset (%s) - clearing %d crashed setup AP attempt(s)", resetReasonName(resetReason), attempts);
        attempts = 0;
    }
    if (attempts >= SETUP_AP_MAX_BOOT_COUNT) {
        logf("Setup AP window crashed %d times in a row - skipping until the next power cycle", attempts);
        return;
    }
    // Counted before the window opens, so a crash inside it (or in the teardown below) stays counted.
    writeSetupApAttempts(attempts + 1);
    if (remoteRequestId != 0) {
        setupApAckOpened = true;
    }

    // Still worth opening without a camera - the clock/WiFi settings and status work regardless,
    // the "/frame" handler just answers 503 when it gets no frame.
    if (!initCamera(wantNightLongExposure())) {
        logLine("Camera init failed - setup AP window opening without a live view");
    }
    ensureIrFilter(IrFilter::Day);   // True colours in the live view (the LEDs stay off for it)
    runSetupApWindow();

    // Same teardown loop() does after every wake - must happen before connectWiFiAndSyncTime()
    // switches to STA. See the long comment at the end of runSetupApWindow() for why that
    // function doesn't do this itself: the sys_evt crash it describes was with the BT controller
    // still live, which can't be the case here while SETUP_AP_ENABLE_BLE_ADVERTISING is 0.
    WiFi.disconnect(true);
    WiFi.mode(WIFI_OFF);

    // Got all the way through - this attempt didn't crash, so it doesn't count against the budget.
    writeSetupApAttempts(0);
}

// Changes the coil direction, after which the filter's position means the opposite and the light check
// is worth repeating.
bool setIrFilterReversed(bool reversed)
{
    irFilterPosition = IrFilter::Unknown;
    irLightPathChecked = false;
    irLastCheck[0] = '\0';
    return irDriver.setReversed(reversed);
}

// Puts a direction fixed on the website into effect - see DeviceConfig::irFilterDirection.
void applyIrFilterDirection()
{
    if (deviceConfig.irFilterDirection == "auto") {
        return;
    }
    bool wanted = deviceConfig.irFilterDirection == "reversed";
    if (irDriver.reversed() != wanted) {
        bool saved = setIrFilterReversed(wanted);
        logf("IR filter direction set to %s by the server%s", deviceConfig.irFilterDirection.c_str(), saved ? "" : " - could NOT BE SAVED");
    }
}

// Moves the IR-cut filter if it isn't already where it's wanted. No-op without an IR board.
void ensureIrFilter(IrFilter wanted)
{
    if (!irDriver.present()) {
        return;
    }
    applyIrFilterDirection();
    if (irFilterPosition == wanted) {
        return;
    }
    bool moved = irDriver.moveFilter(wanted);
    irFilterPosition = moved ? wanted : IrFilter::Unknown;   // Unknown = try again next time
    logf("IR-cut filter to %s: %s", wanted == IrFilter::Night ? "night" : "day", moved ? "ok" : "FAILED (I2C)");
}

// See the comment at runWakeCycle()'s initCamera() call.
bool wantNightLongExposure()
{
    return deviceConfig.enableLongExposureAtNight
           && deviceConfig.cameraModel != "OV2640"
           && isNightForExposure(time(nullptr), deviceConfig.geoLat, deviceConfig.geoLon);
}

// Powers up the sensor config, esp_camera_init()s it and applies tuning/orientation - factored
// out of runWakeCycle() so maybeRunSetupApWindow() can bring the camera up for its live view
// before this boot's sync, then deinit it again for runWakeCycle() to re-init with the
// night-exposure choice that needs the synced clock. Camera power (setCameraPower()) must
// already be on. Returns false if esp_camera_init() failed.
bool initCamera(bool nightLongExposure)
{
    // Enable / disable power save mode (1 disabled, 0 enabled)
    pinMode(BOARD_POWER_SAVE_MODE_PIN, OUTPUT);
    digitalWrite(BOARD_POWER_SAVE_MODE_PIN, HIGH);

    camera_config_t config;
    config.ledc_channel = LEDC_CHANNEL_0;
    config.ledc_timer = LEDC_TIMER_0;
    config.pin_d0 = CAMERA_Y2_PIN;
    config.pin_d1 = CAMERA_Y3_PIN;
    config.pin_d2 = CAMERA_Y4_PIN;
    config.pin_d3 = CAMERA_Y5_PIN;
    config.pin_d4 = CAMERA_Y6_PIN;
    config.pin_d5 = CAMERA_Y7_PIN;
    config.pin_d6 = CAMERA_Y8_PIN;
    config.pin_d7 = CAMERA_Y9_PIN;
    config.pin_xclk = CAMERA_XCLK_PIN;
    config.pin_pclk = CAMERA_PCLK_PIN;
    config.pin_vsync = CAMERA_VSYNC_PIN;
    config.pin_href = CAMERA_HREF_PIN;
    config.pin_sccb_sda = CAMERA_SIOD_PIN;
    config.pin_sccb_scl = CAMERA_SIOC_PIN;
    config.pin_pwdn = CAMERA_PWDN_PIN;
    config.pin_reset = CAMERA_RESET_PIN;
    config.xclk_freq_hz = nightLongExposure ? deviceConfig.longExposureXclkHz : 20000000;
    // Highest we ever want (OV5640's max). esp_camera_init() probes the sensor internally and
    // automatically clamps this down to whatever that sensor actually supports (e.g. OV2640 ->
    // UXGA, its native ~2MP max) *before* sizing the DMA receive buffer for it - so the buffer
    // and the resolution always agree. Do NOT try to raise the resolution after init via
    // sensor->set_framesize() instead - the DMA buffer stays sized for whatever was requested
    // here, so upsizing afterwards overflows it (cam_hal: "FB-OVF", then capture failures).
    config.frame_size = FRAMESIZE_QSXGA;   // 2560x1920
    config.pixel_format = PIXFORMAT_JPEG;  // JPEG formart
    config.grab_mode = CAMERA_GRAB_WHEN_EMPTY;
    config.fb_location = CAMERA_FB_IN_PSRAM;
    config.jpeg_quality = CAPTURE_JPEG_QUALITY;   // See CAPTURE_JPEG_QUALITY_FALLBACK - capturePhoto() may drop it per-shot
    config.fb_count = 2;

    // camera init
    esp_err_t err = esp_camera_init(&config);
    if (err != ESP_OK) {
        logf("Camera init failed with error 0x%x", err);
        return false;
    }

    irNormalFrameLines = 0;   // init rewrites the frame length

    sensor_t *s = esp_camera_sensor_get();
    // initial sensors are flipped vertically and colors are a bit saturated
    if (s->id.PID == OV3660_PID) {
        s->set_vflip(s, 1);        // flip it back
        s->set_brightness(s, 1);   // up the brightness just a bit
        s->set_saturation(s, -2);  // lower the saturation
    }

    // Identify the sensor from its PID purely to record it - actual resolution was already
    // decided by esp_camera_init()'s own clamping (see config.frame_size above), nothing further
    // to do about that here. deviceConfig.cameraModel is only used as a fallback label for a PID
    // this firmware doesn't recognise, and is otherwise kept in sync with what's actually
    // detected so it's visible in CONFIG_FILE without needing a fresh detection pass.
    String detectedModel;
    if (s->id.PID == OV5640_PID) {
        detectedModel = "OV5640";
    } else if (s->id.PID == OV2640_PID) {
        detectedModel = "OV2640";
    } else {
        logf("Unrecognised camera PID 0x%04x - keeping configured cameraModel (%s)", s->id.PID, deviceConfig.cameraModel.c_str());
        detectedModel = deviceConfig.cameraModel;
    }
    if (detectedModel != deviceConfig.cameraModel) {
        logf("Camera model detected as %s (config had %s) - updating " CONFIG_FILE, detectedModel.c_str(), deviceConfig.cameraModel.c_str());
        deviceConfig.cameraModel = detectedModel;
        writeDeviceConfig(deviceConfig);
    }

    // AEC/AWB tuning - explicit rather than relying on driver defaults, which have drifted
    // between esp32-camera versions and differ between the OV5640/OV2640 drivers.
    s->set_whitebal(s, 1);        // auto white balance on
    s->set_awb_gain(s, 1);        // let AWB adjust the R/B gains, not just report a mode
    s->set_exposure_ctrl(s, 1);   // auto exposure on
    s->set_aec2(s, 1);            // DSP-based AEC - noticeably steadier than the sensor's own AEC
    s->set_ae_level(s, 0);        // neutral target exposure, no bias
    s->set_gain_ctrl(s, 1);       // auto gain on

    // Overrides the auto-exposure settings just above - see setupCameraNightExposure()'s comment
    // for what this does and doesn't achieve compared to the Raspberry Pi units' long exposure.
    // Gated on the sensor actually detected this boot (detectedModel), not the
    // nightLongExposure/deviceConfig.cameraModel check that picked config.xclk_freq_hz above -
    // that one only had last boot's PID detection (or the default) to go on.
    if (nightLongExposure && detectedModel == "OV5640") {
        setupCameraNightExposure(s);
    }

    // Mounting-orientation correction, set centrally on the server (see DeviceConfig /
    // applyConfigFields) - lets a camera be physically mounted upside down or mirrored without
    // a firmware change. Applied after the OV3660 fixup above, so it's the final word on
    // orientation regardless of sensor variant.
    s->set_vflip(s, deviceConfig.vflip ? 1 : 0);
    s->set_hmirror(s, deviceConfig.hflip ? 1 : 0);

    return true;
}

// Switches the sensor from auto exposure to a fixed exposure pinned at its maximum - the closest
// the OV5640 driver gets to the Raspberry Pi units' camera.enable_long_exposure_at_night /
// ExposureTime (see scripts/savePhotos.py). Only called from runWakeCycle() when
// deviceConfig.enableLongExposureAtNight is set, it's night (see isNightForExposure()), and the
// detected sensor is OV5640.
//
// How this differs from the Pi: libcamera lets Picamera2 ask the IMX708 for an explicit
// ExposureTime in microseconds, up to several seconds. The esp32-camera OV5640 driver has no such
// control - sensor->set_aec_value() only accepts a value up to the sensor's *current* frame
// length in lines (register 0x380e/0x380f, read internally - see set_aec_value() in the
// component's ov5640.c), i.e. at most one frame period. The only lever the driver's public
// sensor_t API gives us to stretch that ceiling is to slow the whole pixel clock down by lowering
// camera_config_t.xclk_freq_hz before esp_camera_init() - set_framesize() in ov5640.c derives
// every PLL register from sensor->xclk_freq_hz, so a lower xclk means a proportionally longer
// wall-clock duration per frame/line even though the line-count ceiling itself doesn't change.
// runWakeCycle() already switches config.xclk_freq_hz to deviceConfig.longExposureXclkHz before
// esp_camera_init() for this reason (see nightLongExposure there) - this function just:
//   1. Turns auto exposure off (set_exposure_ctrl(0)) so the sensor's own AEC doesn't fight the
//      manual value set below.
//   2. Pins aec_value to the sensor's maximum for whatever frame length is currently configured -
//      set_aec_value() clamps internally to that ceiling, so passing a deliberately oversized
//      value is enough; there's no need to separately read the real ceiling back out first.
// Gain is left on auto (set_gain_ctrl(1), set further up in runWakeCycle) so AGC can still
// brighten the image on top of the maxed-out exposure if that alone isn't enough - as close as
// this hardware gets to the Pi's paired ExposureTime/AnalogueGain.
//
// OV2640 has no comparable lever - its set_aec_value() ceiling is a hardcoded 1200, unrelated to
// frame timing (see ov2640.c) - so runWakeCycle() never calls this for a detected/configured
// OV2640; enableLongExposureAtNight is simply a no-op there.
//
// NOT verified against real hardware: DEFAULT_LONG_EXPOSURE_XCLK_HZ was picked from the OV5640
// driver's own PLL math (see that macro's comment), not measured on a device, and the OV5640
// datasheet's PLL/VCO valid ranges aren't enforced anywhere in this driver - an unsuitable
// longExposureXclkHz could plausibly stop the sensor's PLL from locking rather than just slowing
// it down. Confirm actual exposure time and image quality on a real unit before enabling this
// fleet-wide, and retune deviceConfig.longExposureXclkHz (config.json, no reflash needed) if it
// needs adjusting.

// Grabs one JPEG frame and writes it to CAMERA_DIR - the whole of what used to be inline in
// runWakeCycle() below, factored out so captureIfDueDuringUpload() can call it mid-upload too
// (support mode only) without duplicating the warmup/retry/save logic. Assumes the camera is
// already powered and initialised (see runWakeCycle()) - never touches camera power/init itself.
// Returns the DatedPath used for this capture - runWakeCycle()'s first telemetry snapshot reuses
// it so that snapshot lines up with the image it accompanies, same as before this was factored out.
// Wakes can come more often than captures: the board wakes every min(cameraIntervalS,
// autoSyncPeriodS) (see computeSleepSeconds()), so e.g. photos every 15 min with a sync - telemetry
// out, config back - every minute, which lets a config change (shorter interval, support mode)
// take effect within a minute instead of waiting out the photo interval.
#define CAPTURE_EARLY_TOLERANCE_S 5   // a wake this close before the due time counts as on time (RTC wake jitter)
#define SYNC_EARLY_TOLERANCE_S    5   // same idea for autoSyncPeriodS - see runWakeCycle()'s needsSync

// The photo interval actually in force - cameraIntervalS, floored at low battery the same way
// the wake interval is (see applyLowBatteryIntervalFloor()).
uint32_t effectiveCaptureIntervalS()
{
    return applyLowBatteryIntervalFloor(deviceConfig.cameraIntervalS, get_battery_percent(get_battery_voltage()));
}

// Seconds until the next capture is due - 0 if due now (or no capture yet this power-up, or the
// clock has gone backwards past the last one, e.g. a correcting sync).
uint32_t secondsUntilNextCapture()
{
    if (lastCaptureSlotUtc == 0) {
        return 0;
    }
    time_t now = time(nullptr);
    if (now < lastCaptureSlotUtc) {
        return 0;
    }
    time_t due = lastCaptureSlotUtc + (time_t)effectiveCaptureIntervalS();
    return now + CAPTURE_EARLY_TOLERANCE_S >= due ? 0 : (uint32_t)(due - now);
}

bool captureDueNow()
{
    return secondsUntilNextCapture() == 0;
}

// Called by capturePhoto() - advances the grid by one interval if this capture is within an
// interval of its due time, otherwise (first capture, long gap, clock jump) restarts it from now.
void recordCaptureSlot()
{
    time_t now = time(nullptr);
    uint32_t intervalS = effectiveCaptureIntervalS();
    if (lastCaptureSlotUtc != 0 && now >= lastCaptureSlotUtc) {
        time_t due = lastCaptureSlotUtc + (time_t)intervalS;
        if (now + CAPTURE_EARLY_TOLERANCE_S >= due && now < due + (time_t)intervalS) {
            lastCaptureSlotUtc = due;
            return;
        }
    }
    lastCaptureSlotUtc = now;
}

#define JPEG_SD_WRITE_ATTEMPTS 3

// Writes a captured JPEG to SD and checks it all got there. The write's return value used to be
// ignored, so a short write still logged "JPG was written successfully" and the truncated file was
// uploaded as is. esp32 3 uploaded at least five cut-off images 2026-12-09/10, e.g. 667278 bytes
// captured -> 393216 on the card, always a 4 KB multiple (a write that stopped partway). Cause
// not known yet; the "Short JPEG write" lines this logs should help.
// Checks the count write() reports, then reopens the file and checks its size on the card (a
// failure while flushing at close() is otherwise invisible). On a short file: deletes it and tries
// again, up to JPEG_SD_WRITE_ATTEMPTS times. Returns false, with no file left behind, if every
// attempt failed. (Success is kept in plain variables, never by testing a File after close() -
// see the File::close()/operator bool() note in the coredump upload code.)
bool writeJpegToSd(const String &filename, const uint8_t *buf, size_t len)
{
    for (int attempt = 1; attempt <= JPEG_SD_WRITE_ATTEMPTS; attempt++) {
        uint32_t startTime = millis();
        File jpg = SD.open(filename, "w");
        if (!jpg) {
            logf("JPEG file create failed (attempt %d of %d): %s", attempt, JPEG_SD_WRITE_ATTEMPTS, filename.c_str());
            delay(100);
            continue;
        }
        size_t written = jpg.write(buf, len);
        jpg.close();
        size_t onCard = 0;
        File check = SD.open(filename, "r");
        if (check) {
            onCard = check.size();
            check.close();
        }
        if (written == len && onCard == len) {
            logf("JPG written: %s, %u bytes in %lu ms%s", filename.c_str(), (unsigned)len, millis() - startTime,
                 attempt > 1 ? (" (attempt " + String(attempt) + ")").c_str() : "");
            return true;
        }
        logf("Short JPEG write (attempt %d of %d): write() reported %u of %u bytes, %u on the card, after %lu ms - "
             "free PSRAM %u, free heap %u, voltage %u mV",
             attempt, JPEG_SD_WRITE_ATTEMPTS, (unsigned)written, (unsigned)len, (unsigned)onCard,
             millis() - startTime, (unsigned)ESP.getFreePsram(), (unsigned)ESP.getFreeHeap(), (unsigned)get_battery_voltage());
        SD.remove(filename);
        delay(100);
    }
    logf("JPEG not saved - every write attempt came up short: %s", filename.c_str());
    return false;
}

// Whether the next photo should be lit by the IR LEDs - see DEFAULT_IR_MODE. "auto" stays on
// daytime settings while the clock is unset, since there's no telling whether it's dark.
bool wantIrNight()
{
    if (!irDriver.present() || deviceConfig.irMode == "off") {
        return false;
    }
    if (deviceConfig.irMode == "night") {
        return true;
    }
    struct tm unused;
    return localTimeIfSynced(&unused)
           && isNightForExposure(time(nullptr), deviceConfig.geoLat, deviceConfig.geoLon, IR_NIGHT_SUN_ALTITUDE_DEG);
}

// Sets the exposure for a lit photo, with the LEDs already on: tries one, reads back the sensor's
// average brightness, and corrects until it's right. The sensor's own auto gain is too slow for
// this - it was still at 55x, on a pure white frame, when the photo was taken (2026-12-27) - and
// can't adjust the exposure time, which is what keeps gain (so noise) low. Starts from the last
// photo's result, so it usually only has to confirm it. Undone by clearIrExposure().
void meterIrExposure(sensor_t *s)
{
    if (s->id.PID != OV5640_PID) {
        return;
    }
    if (irNormalFrameLines == 0) {
        int frameLines = s->get_reg(s, 0x380e, 0xFFFF);
        if (frameLines <= NIGHT_EXPOSURE_MARGIN_LINES) {
            logLine("Couldn't read the sensor's frame length - IR photo keeps the normal exposure");
            return;
        }
        irNormalFrameLines = frameLines;
    }
    // If the camera was started on the faster daytime clock (setup hotspot before the clock was set,
    // or irMode "night" in daylight), allow more lines to make up the same exposure time.
    float clockRatio = max(1.0f, (float)s->xclk_freq_hz / (float)max((uint32_t)1000000, deviceConfig.longExposureXclkHz));
    float lineMs = IR_LINE_MS_AT_8MHZ * 8000000.0f / s->xclk_freq_hz;
    int normalLines = irNormalFrameLines - NIGHT_EXPOSURE_MARGIN_LINES;
    int maxLines = min(65535, (int)(irNormalFrameLines * deviceConfig.irExposureMultiplier * clockRatio)) - NIGHT_EXPOSURE_MARGIN_LINES;
    float minLight = IR_MIN_EXPOSURE_LINES;
    float maxLight = (float)maxLines * deviceConfig.irMaxGain;

    s->set_aec2(s, 0);           // on the OV5640 this is its automatic night mode, which changes the frame length itself
    s->set_exposure_ctrl(s, 0);
    s->set_gain_ctrl(s, 0);

    uint32_t startedMs = millis();
    float light = irLastLight > 0 ? irLastLight : normalLines * 2.0f;
    int frameLines = max(irNormalFrameLines, s->get_reg(s, 0x380e, 0xFFFF));
    IrExposure exposure = {};
    int brightness = 0;
    int steps = 0;
    bool failed = false;
    while (true) {
        light = constrain(light, minLight, maxLight);
        exposure = splitIrLight(light, normalLines, maxLines, deviceConfig.irMaxGain);
        int previousFrameLines = frameLines;
        frameLines = max(irNormalFrameLines, exposure.lines + NIGHT_EXPOSURE_MARGIN_LINES);
        // The exposure has to fit the frame at every moment, so lengthen the frame first but shorten it last.
        if (frameLines > previousFrameLines) {
            failed |= s->set_reg(s, 0x380e, 0xFFFF, frameLines) < 0;
        }
        failed |= s->set_aec_value(s, exposure.lines) != 0;
        if (frameLines <= previousFrameLines) {
            failed |= s->set_reg(s, 0x380e, 0xFFFF, frameLines) < 0;
        }
        // Not set_agc_gain(), which only does whole numbers. The register is gain x 16.
        failed |= s->set_reg(s, 0x350a, 0x3FF, constrain((int)(exposure.gain * 16), 16, 0x3FF)) < 0;

        // The frame in progress finishes on the old settings, then two on the new ones.
        delay((uint32_t)((previousFrameLines + 2 * frameLines) * lineMs) + 100);
        brightness = s->get_reg(s, 0x56a1, 0xFF);
        steps++;
        if (failed || brightness < 0 || irBrightnessOk(brightness) || steps >= IR_METER_MAX_STEPS
            || (brightness < IR_BRIGHTNESS_OK_MIN && light >= maxLight)
            || (brightness > IR_BRIGHTNESS_OK_MAX && light <= minLight)) {
            break;
        }
        light = nextIrLight(light, brightness);
    }
    irLastLight = failed ? 0 : light;
    irJpegQuality = exposure.gain <= IR_LOW_NOISE_GAIN ? IR_JPEG_QUALITY
                    : exposure.gain <= IR_MEDIUM_NOISE_GAIN ? IR_JPEG_QUALITY_MEDIUM : IR_JPEG_QUALITY_NOISY;
    s->set_quality(s, irJpegQuality);
    logf("IR metering: %d step(s) in %lu ms - exposure %.0f ms, gain %.1fx, brightness %d%s%s", steps, millis() - startedMs,
         exposure.lines * lineMs, exposure.gain, brightness,
         irBrightnessOk(brightness) ? "" : brightness < IR_BRIGHTNESS_OK_MIN ? " (too dark)" : " (too bright)",
         failed ? " - SENSOR WRITE FAILED" : "");
}

// Back to normal for an unlit photo, when the camera has stayed on since a lit one (support mode).
void clearIrExposure(sensor_t *s)
{
    if (irNormalFrameLines == 0) {
        return;
    }
    s->set_reg(s, 0x380e, 0xFFFF, irNormalFrameLines);
    irNormalFrameLines = 0;
    s->set_gain_ctrl(s, 1);
    s->set_quality(s, CAPTURE_JPEG_QUALITY);
    s->set_aec2(s, 1);   // as initCamera() leaves it
    if (wantNightLongExposure()) {
        setupCameraNightExposure(s);
    } else {
        s->set_exposure_ctrl(s, 1);
    }
}

struct IrLightReading {
    int brightness[2][2];   // [night position][LEDs on], 0-255
    int fromLeds(int night) const { return brightness[night][1] - brightness[night][0]; }
};

// The measuring half of checkIrLightPath(): brightness with the LEDs off and on, in the day position
// then the night one. False if the IR board stopped responding.
bool measureIrLight(sensor_t *s, IrLightReading &reading)
{
    for (int night = 0; night < 2; night++) {
        irFilterPosition = IrFilter::Unknown;   // always pulse it, wherever it's thought to be
        ensureIrFilter(night ? IrFilter::Night : IrFilter::Day);
        for (int lit = 0; lit < 2; lit++) {
            if (irFilterPosition == IrFilter::Unknown || (lit ? !irDriver.ledsOn() : !irDriver.allOff())) {
                logLine("IR check abandoned - IR board didn't respond");
                irDriver.allOff();
                return false;
            }
            delay(IR_CHECK_SETTLE_MS);
            reading.brightness[night][lit] = s->get_reg(s, 0x56a1, 0xFF);
        }
    }
    irDriver.allOff();
    logf("IR check (brightness LEDs off/on): day position %d/%d, night position %d/%d",
         reading.brightness[0][0], reading.brightness[0][1], reading.brightness[1][0], reading.brightness[1][1]);
    return true;
}

// Whether the LEDs show up far better in one position than the other - far enough to act on.
bool irClearlyBetter(int fromLeds, int fromLedsOther)
{
    return fromLeds >= IR_CHECK_CLEAR_DIFFERENCE && fromLeds >= 3 * max(fromLedsOther, 1);
}

// Measures how much LED light reaches the sensor with the filter in each position, at a fixed
// exposure and gain, and logs the result. Tells apart a filter wired back to front (more light in
// the day position), something else blocking IR such as a coated lens (hardly any in either), and
// simply not enough light. Takes ~10 s, so once per reset, before the first lit photo. Uses the
// sensor's own brightness average, so no frames are grabbed. Leaves the filter in the night position.
//
// A clearly reversed filter is corrected here, by swapping the saved coil direction, so a unit
// wired the wrong way round needs no visit. The swap is only kept if measuring again agrees - a
// passing headlight could fake one reading. Wires swapped back later are corrected the same way,
// after the power cycle that takes.
void checkIrLightPath(sensor_t *s)
{
    if (irLightPathChecked || s->id.PID != OV5640_PID) {
        return;
    }
    irLightPathChecked = true;
    s->set_aec2(s, 0);
    int lines = s->get_reg(s, 0x380e, 0xFFFF);
    s->set_exposure_ctrl(s, 0);
    s->set_aec_value(s, lines - NIGHT_EXPOSURE_MARGIN_LINES);
    s->set_gain_ctrl(s, 0);
    s->set_agc_gain(s, IR_CHECK_GAIN);

    IrLightReading reading;
    if (!measureIrLight(s, reading)) {
        return;
    }
    int day = reading.fromLeds(0);
    int night = reading.fromLeds(1);

    const char *verdict;
    if (irClearlyBetter(day, night) && deviceConfig.irFilterDirection != "auto") {
        verdict = "filter is BACK TO FRONT, but its direction is fixed on the website";
    } else if (irClearlyBetter(day, night)) {
        bool original = irDriver.reversed();
        logLine("IR check: filter is back to front - swapping the coil direction and measuring again");
        bool saved = irDriver.setReversed(!original);
        IrLightReading again;
        if (measureIrLight(s, again) && irClearlyBetter(again.fromLeds(1), again.fromLeds(0))) {
            verdict = saved ? "filter was back to front, corrected" : "filter was back to front, corrected but NOT SAVED";
            reading = again;
        } else {
            irDriver.setReversed(original);
            irFilterPosition = IrFilter::Unknown;
            verdict = "filter looked back to front, but a second measurement disagreed";
        }
    } else if (day < 4 && night < 4) {
        verdict = "hardly any LED light seen (nothing in range, LEDs unlit, or IR blocked)";
    } else if (night > day * 3 / 2) {
        verdict = "filter working";
    } else {
        verdict = "no clear difference between filter positions";
    }
    snprintf(irLastCheck, sizeof(irLastCheck), "%s (LED light: day %d, night %d)", verdict, reading.fromLeds(0), reading.fromLeds(1));
    logf("IR check: %s", irLastCheck);
}

// Puts the filter where this photo needs it, sets colour or greyscale to match, and lights the
// LEDs at night. Returns whether they're lit - the caller switches them off once it has its frame.
// Decided per photo rather than at initCamera(), so support mode follows dusk and dawn too.
bool prepareIrForCapture()
{
    if (!irDriver.present()) {
        return false;
    }
    bool night = wantIrNight();
    sensor_t *sensor = esp_camera_sensor_get();
    if (night && sensor) {
        checkIrLightPath(sensor);
    }
    ensureIrFilter(night ? IrFilter::Night : IrFilter::Day);
    if (sensor) {
        // 2 = greyscale: IR light has no real colour, just a purple cast
        sensor->set_special_effect(sensor, night && !deviceConfig.irColour ? 2 : 0);
    }
    if (!night) {
        if (sensor) {
            clearIrExposure(sensor);
        }
        return false;
    }
    if (!irDriver.ledsOn()) {
        logLine("IR LEDs failed to switch on (I2C)");
        if (sensor) {
            clearIrExposure(sensor);
        }
        return false;
    }
    irLitAtMs = millis();
    if (sensor) {
        meterIrExposure(sensor);
    }
    delay(10);
    if (irDriver.fault()) {
        logLine("IR driver reports a fault with the LEDs on (over-current, over-temperature or low supply)");
    }
    return true;
}

// scheduled: false for an ad-hoc capture (see adhocRequestPending) - it leaves the capture
// schedule (lastCaptureSlotUtc / nextCaptureDueMs) alone. saved: set to whether the JPEG made it
// onto the SD card.
DatedPath capturePhoto(TelemetryCounts &counts, bool scheduled, bool *saved)
{
    if (saved) {
        *saved = false;
    }
    // The first frame(s) out of a freshly (re)started sensor are usually still mid-convergence on
    // exposure/white balance - especially here, since the camera gets fully powered off between
    // every single wake (see setCameraPower(false) below), so this settling happens on every
    // capture, not just once at first boot. Grab and discard a few before keeping one, so the
    // saved image reflects the sensor's settled AEC/AWB state rather than whatever it started at.
    // Tunable via deviceConfig.cameraWarmupFrames (config.json / API) without a reflash.
    bool irLit = prepareIrForCapture();
    uint8_t warmupFrames = deviceConfig.cameraWarmupFrames;
    if (irLit && warmupFrames < IR_MIN_WARMUP_FRAMES) {
        warmupFrames = IR_MIN_WARMUP_FRAMES;
    }
    for (uint8_t i = 0; i < warmupFrames; i++) {
        camera_fb_t *warmupFrame = esp_camera_fb_get();
        if (warmupFrame) {
            esp_camera_fb_return(warmupFrame);
        }
        delay(100);
    }

    // See IMAGE_SEQ_FILE. The exists() check is belt-and-braces against a lost/reset sequence
    // file: an unsynced image's name repeats if the sequence and raw clock both do, and it's
    // exactly those images that must never be overwritten.
    DatedPath datedPath = getDatedPath(nextImageSequence());
    for (int attempt = 0; attempt < 5; attempt++) {
        String candidate = String(datedPath.synced ? CAMERA_DIR : UNSYNCED_CAMERA_DIR) + "/" + datedPath.dirPath + "/" + datedPath.leafName + ".jpeg";
        if (!SD.exists(candidate)) {
            break;
        }
        logf("%s already exists - taking the next sequence number", candidate.c_str());
        datedPath = getDatedPath(nextImageSequence());
    }

    // Capture camera photo. A single retry costs at most one more frame period if the first
    // attempt comes back NULL (timeout, DMA hiccup, transient SCCB error) - cheap insurance
    // against losing the whole wake cycle to one bad frame, most likely to matter at night
    // where a slower clock/near-ceiling exposure (see setupCameraNightExposure()) leaves less
    // margin than the normal daytime capture.
    //
    // Logged every cycle (not just on failure) so PSRAM free/largest-block has a baseline to
    // compare a failure against - e.g. distinguishing a fragmented/exhausted heap from the
    // "Failed to get frame: timeout" the driver itself logs (see fileLogVprintf()) when it isn't.
    logf("Free PSRAM before capture: %u bytes (largest block %u)",
         heap_caps_get_free_size(MALLOC_CAP_SPIRAM), heap_caps_get_largest_free_block(MALLOC_CAP_SPIRAM));

    int jpegQuality = irNormalFrameLines != 0 ? irJpegQuality : CAPTURE_JPEG_QUALITY;
    int fallbackQuality = irNormalFrameLines == 0 ? CAPTURE_JPEG_QUALITY_FALLBACK
                          : irJpegQuality == IR_JPEG_QUALITY_NOISY ? IR_JPEG_QUALITY_FALLBACK_NOISY : IR_JPEG_QUALITY_FALLBACK;
    uint32_t grabStartedMs = millis();
    camera_fb_t *frame = esp_camera_fb_get();
    if (irLit) {
        // Read back from the sensor, to show it really is using what meterIrExposure() asked for.
        sensor_t *sensor = esp_camera_sensor_get();
        if (sensor && sensor->id.PID == OV5640_PID) {
            logf("IR photo: grab took %lu ms, exposure %d of %d lines, gain %.1fx, average brightness %d", millis() - grabStartedMs,
                 sensor->get_reg(sensor, 0x3500, 0x0FFFFF) >> 4, sensor->get_reg(sensor, 0x380e, 0xFFFF),
                 (sensor->get_reg(sensor, 0x350a, 0x3FF)) / 16.0f, sensor->get_reg(sensor, 0x56a1, 0xFF));
        }
    }
    if (!frame) {
        // Most likely cause (by far, going by esp32 2's day-fail/night-OK pattern) is a JPEG too
        // big for the driver's fixed buffer - see CAPTURE_JPEG_QUALITY_FALLBACK. Retrying at the
        // same quality can never fix that, so drop quality for the retry; still covers a one-off
        // timeout/DMA hiccup just as well.
        sensor_t *sensor = esp_camera_sensor_get();
        if (sensor) {
            logf("First capture attempt failed, retrying at JPEG quality %d (was %d) in case the frame overflowed the buffer...",
                 fallbackQuality, jpegQuality);
            sensor->set_quality(sensor, fallbackQuality);
            for (int attempt = 1; attempt <= CAPTURE_FALLBACK_ATTEMPTS && !frame; attempt++) {
                frame = esp_camera_fb_get();
                if (frame) {
                    logf("Fallback-quality capture succeeded on attempt %d (%u bytes)", attempt, frame->len);
                }
            }
            // Back to full quality for the next shot - support mode keeps the camera initialised
            // across many captures (see captureIfDueDuringUpload()), so this would otherwise stick.
            sensor->set_quality(sensor, jpegQuality);
        } else {
            logLine("First capture attempt failed, retrying once...");
            frame = esp_camera_fb_get();
        }
    } else {
        logf("Captured at JPEG quality %d (%u bytes)", jpegQuality, frame->len);
    }

    // Before the SD write, which can take seconds
    if (irLit) {
        bool off = irDriver.allOff();
        logf("IR LEDs %s after %lu ms", off ? "off" : "FAILED to switch off", millis() - irLitAtMs);
    }

    if (frame) {

        // Stored under CAMERA_DIR/yyyy/mm/dd/hh/ rather than directly in CAMERA_DIR - keeps
        // any single directory small no matter how large the backlog grows. Unsynced captures
        // go to UNSYNCED_CAMERA_DIR instead until reconcileUnsyncedCaptures() can date them.
        String dirPath = String(datedPath.synced ? CAMERA_DIR : UNSYNCED_CAMERA_DIR) + "/" + datedPath.dirPath;
        ensureDirExists(dirPath);

        String filename = dirPath + "/" + datedPath.leafName + ".jpeg";

        if (writeJpegToSd(filename, frame->buf, frame->len)) {
            counts.pendingImages++;
            if (saved) {
                *saved = true;
            }
        }

        esp_camera_fb_return(frame);
    } else {
        logLine("Capturing camera failed!");
    }

    // Anchors the next due time to this capture's own timestamp rather than a fixed wall-clock
    // grid, so consecutive captures land as close to cameraIntervalS apart as the upload/GPS/
    // connect work in between allows - see captureIfDueDuringUpload() and loop()'s support-mode
    // delay, which schedule off this instead of just delaying a flat cameraIntervalS every time.
    if (scheduled) {
        nextCaptureDueMs = millis() + deviceConfig.cameraIntervalS * 1000UL;
        recordCaptureSlot();
    }

    return datedPath;
}

// Called between files in the upload loops (see uploadPendingTelemetry()/uploadPendingImages())
// so a slow or large backlog doesn't push a whole cameraIntervalS (or more) past due before the
// next shot gets taken. Support mode only: a normal field wake takes exactly one photo (at the
// top of runWakeCycle()) and heads straight back to deep sleep, so there's no mid-cycle schedule
// to keep to there. Safe to call capturePhoto() directly here - the camera stays powered and
// initialised for the whole of runWakeCycle() regardless of how many extra captures this takes
// (see loop(), which only tears the camera down after runWakeCycle() returns).
void captureIfDueDuringUpload(TelemetryCounts &counts, bool nightCheckin)
{
    // A night check-in wake is defined to take exactly one photo (see runWakeCycle()) -
    // sleepDuringNight's whole point is fewer captures overnight, and
    // NIGHT_CHECKIN_UPLOAD_BATCH_MULTIPLIER deliberately lets these uploads run well past
    // cameraIntervalS to use that slack draining the backlog. Without this guard, a long-running
    // night upload would trip the "due" check below on cameraIntervalS's (daytime) cadence anyway
    // and take extra photos - defeating the point of both.
    if (nightCheckin) {
        return;
    }

    // LGH - I'm not sure about this logic...
    // if (!deviceConfig.supportMode) {
    //     return;
    // }

    // Unsigned-subtraction "is it due" check - tolerates millis() wrapping every ~49 days, unlike
    // a direct millis() >= nextCaptureDueMs comparison.
    // On a sync-only wake (no capture due when it started - see runWakeCycle()) the camera was
    // never initialised, and bringing it up mid-upload risks the PSRAM fragmentation failure
    // described at maybeRunSetupApWindow(). Leave it: the next wake's sleep is cut short to the
    // capture's due time (see computeSleepSeconds()), so it's only late by this wake's overrun.
    if (esp_camera_sensor_get() == nullptr) {
        return;
    }
    if ((int32_t)(millis() - nextCaptureDueMs) >= 0) {
        logLine("Upload running long - interleaving a capture to keep to cameraIntervalS");
        capturePhoto(counts);
    }
}

void setupCameraNightExposure(sensor_t *s)
{
    s->set_exposure_ctrl(s, 0);    // manual exposure - see comment above

    // Read VTS (frame length, lines) ourselves via the generic register accessor the driver
    // exposes on sensor_t (get_reg with a >0xFF mask reads a 16-bit register - see get_reg() in
    // ov5640.c), so we can back off NIGHT_EXPOSURE_MARGIN_LINES from it - see that macro's
    // comment for why pinning to the literal ceiling isn't safe.
    int vtsLines = s->get_reg(s, 0x380e, 0xFFFF);
    int aecTarget = (vtsLines > NIGHT_EXPOSURE_MARGIN_LINES) ? (vtsLines - NIGHT_EXPOSURE_MARGIN_LINES) : 0xFFFF;
    s->set_aec_value(s, aecTarget);   // set_aec_value() still clamps internally as a backstop
    logf("Night long exposure active: xclk=%dHz, VTS=%d, AEC=%d", s->xclk_freq_hz, vtsLines, aecTarget);
}

// Everything a single wake cycle does: bring the camera up, capture, take/refresh a GPS fix,
// build+upload telemetry, upload any backlogged images, then power the camera back down. This
// is the whole of what used to be setup() below the boot-once battery check above - normally
// that's fine to run only once, since deep sleep resets the chip back through setup() on every
// real wake anyway. Support mode changes that: it keeps the chip running instead of sleeping, so
// loop() calls this again itself, repeatedly, to keep imagery/telemetry flowing meanwhile.
// True when configCheckIntervalS (floored at low battery - see applyLowBatteryConfigCheckFloor())
// is on and that long has passed since config last arrived.
bool configCheckDue(time_t now)
{
    uint32_t intervalS = applyLowBatteryConfigCheckFloor(deviceConfig.configCheckIntervalS,
                                                         get_battery_percent(get_battery_voltage()));
    if (intervalS == 0) {
        return false;
    }
    if (lastConfigCheckUtc == 0 || now < lastConfigCheckUtc) {
        return true;
    }
    return now - lastConfigCheckUtc + SYNC_EARLY_TOLERANCE_S >= (time_t)intervalS;
}

// GET api/Devices/Config - just the device's config, applied the same way as the config that
// comes back with a telemetry/image upload. One small request on a wake that otherwise uploads
// nothing (see runWakeCycle()'s needsConfigCheck).
void checkConfigOnly(const String &deviceId, DeviceConfig &config)
{
    if (!uplinkConnected()) {
        logLine("Config check: uplink down, skipping");
        return;
    }
    // Acknowledges a remote setup-AP window, if one has run since the last check - see
    // setupApAckPending.
    String endpoint = "Devices/Config?serialNumber=" + deviceId;
    uint32_t ackRequestId = setupApAckPending;
    if (ackRequestId != 0) {
        endpoint += "&setupApDone=" + String(ackRequestId) + "&setupApOpened=" + (setupApAckOpened ? "true" : "false");
    }
    String responseBody;
    int statusCode = getApi(g_apiConn, config.apiUrl, endpoint, responseBody);
    closeApiConnection(g_apiConn);   // nothing else goes over it on a config-check wake
    logApiResponse("Config check", statusCode, responseBody);
    if (statusCode == 200) {
        if (ackRequestId != 0) {
            logf("Setup AP request %u acknowledged", (unsigned)ackRequestId);
            setupApAckPending = 0;
        }
        applyDeviceConfigFromApiResponse(responseBody, config);
    }
}

// ---- Two-way network config sync (WiFi/cellular on-off + WiFi network) ----
// Changeable both here (the setup page) and on the website (see Device.WifiEnabled in
// timelapse.core). NETWORK_CONFIG_STATE_FILE holds the server revision last applied or pushed,
// and whether the setup page has changed anything since. A change made here is pushed and wins
// over anything changed on the website meanwhile; otherwise a newer server revision (seen in any
// config response) is fetched and applied. Both NetworkConfig endpoints need the device secret.
struct NetworkConfigState {
    long revision = 0;
    bool dirty = true;   // no file yet (first boot on this firmware): push so the website shows it
};

NetworkConfigState readNetworkConfigState()
{
    NetworkConfigState state;
    File file = SD.open(NETWORK_CONFIG_STATE_FILE, "r");
    if (!file) {
        return state;
    }
    DynamicJsonDocument doc(128);
    DeserializationError err = deserializeJson(doc, file);
    file.close();
    if (!err) {
        state.revision = doc["revision"] | 0L;
        state.dirty = doc["dirty"] | true;
    }
    return state;
}

void writeNetworkConfigState(const NetworkConfigState &state)
{
    DynamicJsonDocument doc(128);
    doc["revision"] = state.revision;
    doc["dirty"] = state.dirty;
    File file = SD.open(NETWORK_CONFIG_STATE_FILE, "w");
    if (!file) {
        logLine("Failed to write " NETWORK_CONFIG_STATE_FILE "!");
        return;
    }
    serializeJson(doc, file);
    file.close();
}

// Called by the setup page's /wifi and /uplinks handlers.
void markNetworkConfigChangedOnBoard()
{
    NetworkConfigState state = readNetworkConfigState();
    state.dirty = true;
    writeNetworkConfigState(state);
}

// 64 hex chars, made once and kept in NVS (flash) rather than on the SD card - it survives an SD
// swap, which would otherwise lock this board out (the API remembers the first secret it sees for
// a serial number). Made lazily, on a connected wake, when the radio is feeding the RNG.
String deviceSecretHeader()
{
    static String header;
    if (header.length() > 0) {
        return header;
    }
    Preferences prefs;
    prefs.begin("envirocam", false);
    String secret = prefs.getString("devsecret", "");
    if (secret.length() != 64) {
        uint8_t bytes[32];
        esp_fill_random(bytes, sizeof(bytes));
        char hex[65];
        for (int i = 0; i < 32; i++) {
            snprintf(hex + i * 2, 3, "%02x", bytes[i]);
        }
        secret = hex;
        prefs.putString("devsecret", secret);
        logLine("Generated a new device secret");
    }
    prefs.end();
    header = "X-Device-Secret: " + secret + "\r\n";
    return header;
}

// Applies a NetworkConfig response body - returns false (nothing changed) if it won't parse.
bool applyNetworkConfigResponse(const String &body, NetworkConfigState &state)
{
    DynamicJsonDocument doc(512);
    if (deserializeJson(doc, body)) {
        logLine("Network config: unreadable response");
        return false;
    }
    long revision = doc["networkConfigRevision"] | -1L;
    if (revision < 0) {
        logLine("Network config: response had no revision");
        return false;
    }
    bool wifiEnabled = doc["wifiEnabled"] | true;
    bool cellularEnabled = doc["cellularEnabled"] | true;
    // Stripped of CR/LF - never valid in a WPA passphrase, and older firmware's network config push
    // left the server holding "<password>\r\n" (see postMultipartForm()'s endPart).
    String ssid = stripCrLf(doc["wifiSsid"] | "");
    String password = stripCrLf(doc["wifiPassword"] | "");

    state.revision = revision;
    if (!wifiEnabled && !cellularEnabled) {
        // The website refuses this; only a push from this board's own setup page could produce
        // it, and then it already matches. Never act on it from the server.
        logLine("Network config: server says both uplinks off - ignoring");
        return true;
    }
    if (wifiEnabled != deviceConfig.wifiEnabled || cellularEnabled != deviceConfig.cellularEnabled) {
        deviceConfig.wifiEnabled = wifiEnabled;
        deviceConfig.cellularEnabled = cellularEnabled;
        writeDeviceConfig(deviceConfig);
    }
    String curSsid, curPassword;
    bool curFromSd = readWifiCredentials(curSsid, curPassword);
    if (ssid.length() == 0) {
        if (curFromSd) {
            SD.remove(WIFI_CREDENTIALS_FILE);
        }
    } else if (!curFromSd || ssid != curSsid || password != curPassword) {
        DynamicJsonDocument creds(256);
        creds["ssid"] = ssid;
        creds["password"] = password;
        File file = SD.open(WIFI_CREDENTIALS_FILE, "w");
        if (file) {
            serializeJson(creds, file);
            file.close();
        } else {
            logLine("Failed to write " WIFI_CREDENTIALS_FILE "!");
        }
    }
    logf("Network config revision %ld applied from server: WiFi %s, cellular %s, network %s",
         revision, wifiEnabled ? "on" : "off", cellularEnabled ? "on" : "off",
         ssid.length() ? ("\"" + ssid + "\"").c_str() : "built-in");
    return true;
}

// Run at the end of a connected wake, after any config response has been seen. New WiFi details
// take effect from the next wake's connection.
void syncNetworkConfig(const String &deviceId, const DeviceConfig &config)
{
    if (!uplinkConnected()) {
        return;
    }
    NetworkConfigState state = readNetworkConfigState();
    String body;

    if (state.dirty) {
        String ssid, password;
        bool fromSd = readWifiCredentials(ssid, password);
        if (!fromSd) {
            ssid = "";       // built-in network - never send the compiled-in password up
            password = "";
        }
        std::vector<HttpFormField> fields = {
            {"SerialNumber", deviceId},
            {"WifiEnabled", config.wifiEnabled ? "true" : "false"},
            {"CellularEnabled", config.cellularEnabled ? "true" : "false"},
            {"WifiSsid", ssid},
            {"WifiPassword", password},
        };
        logLine("Pushing network config changed on the board");
        int status = postMultipartForm(g_apiConn, config.apiUrl, "Devices/NetworkConfig", fields, "", "", nullptr, body,
                                       0, "image/jpeg", deviceSecretHeader());
        if (status == 200) {
            DynamicJsonDocument doc(512);
            if (!deserializeJson(doc, body) && !doc["networkConfigRevision"].isNull()) {
                state.revision = doc["networkConfigRevision"].as<long>();
                state.dirty = false;
                writeNetworkConfigState(state);
                logf("Network config pushed - server now at revision %ld", state.revision);
            }
        } else {
            logf("Network config push failed (status %d) - will retry next connected wake", status);
        }
        return;
    }

    if (g_serverNetworkRevision < 0 || g_serverNetworkRevision <= state.revision) {
        return;   // nothing newer on the server (or no config response seen this wake)
    }
    logf("Server has network config revision %ld (have %ld) - fetching", g_serverNetworkRevision, state.revision);
    int status = getApi(g_apiConn, config.apiUrl, "Devices/NetworkConfig?serialNumber=" + deviceId, body, deviceSecretHeader());
    if (status != 200) {
        logf("Network config fetch failed (status %d)%s", status,
             status == 403 ? " - server has a different secret for this serial (clear Device.DeviceSecretHash if this board replaced another)" : "");
        return;
    }
    if (applyNetworkConfigResponse(body, state)) {
        writeNetworkConfigState(state);
    }
}

// ---- Claim code: adding the camera to a team/site on EnviroEyes ----
// A team admin gets a one-time code on the website (DeviceClaimsController in timelapse.api), the
// installer types it into the setup page (the "/claim" handler), and the next connected wake
// sends it with the device secret - see submitPendingClaim(). The server then makes this camera
// the team's (creating it if this serial number is new) and puts it on the code's viewpoint, if
// it has one. The code is kept on SD until the server gives a definite answer, so a wake with no
// signal just tries again next time.
//
// The code is a one-time credential for the team, so it's never written to the log in full
// (the log is uploaded) - see maskClaimCode().

// Same rules as the server's DeviceClaimCode.Normalise(): 8 characters of Crockford base32,
// case, spaces and dashes ignored, I/L read as 1 and O as 0. Empty if it isn't a valid code.
String normaliseClaimCode(const String &input)
{
    static const char *alphabet = "0123456789ABCDEFGHJKMNPQRSTVWXYZ";
    String code;
    for (size_t i = 0; i < input.length(); i++) {
        char c = toupper((unsigned char)input[i]);
        if (c == '-' || c == ' ' || c == '_') {
            continue;
        }
        if (c == 'I' || c == 'L') {
            c = '1';
        } else if (c == 'O') {
            c = '0';
        }
        if (c == 0 || !strchr(alphabet, c)) {
            return "";
        }
        code += c;
    }
    return code.length() == 8 ? code : "";
}

String displayClaimCode(const String &code)
{
    return code.length() == 8 ? code.substring(0, 4) + "-" + code.substring(4) : code;
}

String maskClaimCode(const String &code)
{
    return code.length() == 8 ? code.substring(0, 4) + "-****" : "****";
}

String readSmallSdFile(const char *path)
{
    File file = SD.open(path, "r");
    if (!file) {
        return "";
    }
    String text = file.readString();
    file.close();
    text.trim();
    return text;
}

bool writeSmallSdFile(const char *path, const String &text)
{
    File file = SD.open(path, "w");
    if (!file) {
        return false;
    }
    size_t written = file.print(text);
    file.close();
    return written == text.length();
}

String readPendingClaimCode()
{
    return normaliseClaimCode(readSmallSdFile(CLAIM_CODE_FILE));
}

// POST api/DeviceClaims/Redeem with the pending code, if there is one. Run once the uplink is up,
// before the config check (which closes the connection). On success the response carries the
// device's config like a config check does, so it's applied straight away.
void submitPendingClaim(const String &deviceId, DeviceConfig &config)
{
    String code = readPendingClaimCode();
    if (code.length() == 0) {
        if (SD.exists(CLAIM_CODE_FILE)) {
            SD.remove(CLAIM_CODE_FILE);   // unreadable/garbled - nothing to send
        }
        return;
    }
    if (!uplinkConnected()) {
        logf("Claim code %s waiting - no uplink this wake", maskClaimCode(code).c_str());
        return;
    }

    std::vector<HttpFormField> fields = {
        {"SerialNumber", deviceId},
        {"Code", code},
    };
    logf("Sending claim code %s", maskClaimCode(code).c_str());
    String body;
    int status = postMultipartForm(g_apiConn, config.apiUrl, "DeviceClaims/Redeem", fields, "", "", nullptr, body,
                                   0, "image/jpeg", deviceSecretHeader());

    DynamicJsonDocument doc(4096);
    bool parsed = !deserializeJson(doc, body);

    if (status == 200) {
        String team = parsed ? String(doc["claim"]["teamName"] | "") : "";
        String site = parsed ? String(doc["claim"]["siteName"] | "") : "";
        String result = "Added to " + (team.length() ? team : String("EnviroEyes"));
        if (site.length()) {
            result += ", on " + site;
        }
        logf("Claim code %s accepted: %s", maskClaimCode(code).c_str(), result.c_str());
        writeSmallSdFile(CLAIM_RESULT_FILE, result + " (code " + maskClaimCode(code) + ")");
        SD.remove(CLAIM_CODE_FILE);
        applyDeviceConfigFromApiResponse(body, config);
        return;
    }

    // A definite no - the same code will never work, so stop sending it. Only when the reply
    // is the claim endpoint's own refusal, which always carries {"error": "..."}: a bare 404 is
    // just as likely a server without the endpoint yet (first field test, 2026-12-10, before the
    // API was deployed - the code was dropped and had to be typed in again), a proxy error page,
    // or an app mid-deploy. Anything else (no connection, 429 too many tries, a server error)
    // keeps it for the next connected wake.
    String error = parsed ? String(doc["error"] | "") : "";
    bool refusal = status == 400 || status == 401 || status == 403 || status == 404 || status == 409 || status == 410;
    bool definite = refusal && error.length() > 0;
    if (error.length() == 0) {
        error = "status " + String(status) + (refusal ? ", no reason given - server may not have the claim endpoint yet" : "");
    }
    if (definite) {
        logf("Claim code %s not accepted: %s", maskClaimCode(code).c_str(), error.c_str());
        writeSmallSdFile(CLAIM_RESULT_FILE, "Code " + maskClaimCode(code) + " not accepted: " + error);
        SD.remove(CLAIM_CODE_FILE);
    } else {
        logf("Claim code %s not sent (%s) - will retry next connected wake", maskClaimCode(code).c_str(), error.c_str());
    }
}

// ---- Over-the-air firmware update ----
// The API offers one image per device (Device.TargetFirmware* - picked on the website's device
// edit page, uploaded on its Firmware page). On a full sync, if that version differs from
// FIRMWARE_VERSION, otaUpdateIfDue() streams it into the idle app partition (app3M_fat9M_16MB.csv
// has two 3 MB slots), checks its SHA-256 and size, makes it the boot partition, and loop()
// restarts into it.
//
// The new image then boots on trial (ESP_OTA_IMG_PENDING_VERIFY - see verifyRollbackLater()): that
// boot forces a sync, and the first config response from the API confirms it
// (otaConfirmTrialIfPending()). If it crashes, hangs or resets first, the bootloader goes back to
// the previous image; if it gets through the wake without reaching the API, loop() rolls it back
// itself. The previous firmware then notices (otaCheckBootState()), counts the failure against
// that version - giving up on it after OTA_MAX_TRIAL_FAILURES - and reports it to the API.
//
// State that has to survive those restarts lives in NVS (Preferences namespace "envirocam", next
// to the device secret), not RTC memory: a restart re-initialises RTC_DATA_ATTR variables.
#define OTA_MIN_BATTERY_PERCENT  40          // don't start a ~1-3 min radio-on download below this
#define OTA_MAX_TRIAL_FAILURES   2           // trial boots a version may fail before it's given up on
#define OTA_IDLE_TIMEOUT_MS      30000       // abort a download that stalls this long
#define OTA_BACKOFF_BASE_S       (30 * 60)   // after a failed download: 30 min, doubling...
#define OTA_BACKOFF_MAX_S        (6 * 3600)  // ...up to 6 h
#define OTA_PREFS_NAMESPACE      "envirocam"

String deviceSecretHeader();

String otaPrefGet(const char *key)
{
    Preferences prefs;
    prefs.begin(OTA_PREFS_NAMESPACE, true);
    String value = prefs.isKey(key) ? prefs.getString(key, "") : String("");
    prefs.end();
    return value;
}

void otaPrefSet(const char *key, const String &value)
{
    Preferences prefs;
    prefs.begin(OTA_PREFS_NAMESPACE, false);
    if (value.length() == 0) {
        prefs.remove(key);
    } else {
        prefs.putString(key, value);
    }
    prefs.end();
}

// Queues a one-line outcome for the API (Device.FirmwareUpdateStatus) - sent on the next sync by
// otaReportStatusIfPending(), kept in NVS until then.
void otaQueueStatus(const String &status)
{
    logLine("Firmware update: " + status);
    otaPrefSet("ota_report", status);
}

// Early every boot (after SD logging is up): logs what's running, notices a trial boot, and
// notices an update that didn't stick (the bootloader or loop() rolled it back).
void otaCheckBootState()
{
    if (esp_reset_reason() != ESP_RST_DEEPSLEEP) {
        // Skips "ENVIROCAM_FW|" - prints "<board>|<version>|". Using the marker itself is also
        // what keeps it in the image for the server to find.
        logf("Firmware: %s", FIRMWARE_ID_MARKER + 13);
    }

    const esp_partition_t *running = esp_ota_get_running_partition();
    esp_ota_img_states_t state;
    if (running != nullptr && esp_ota_get_state_partition(running, &state) == ESP_OK &&
        state == ESP_OTA_IMG_PENDING_VERIFY) {
        g_otaTrial = true;
        logf("Trial boot of firmware %s - kept once it reaches the server this wake, otherwise the previous "
             "firmware comes back", FIRMWARE_VERSION);
    }

    String pending = otaPrefGet("ota_pending");
    if (pending.length() == 0 || pending == FIRMWARE_VERSION) {
        return;   // nothing in flight, or this is the new image (confirmed later, or on trial now)
    }
    // We restarted into `pending` and are now running something else: it was rolled back.
    String why = otaPrefGet("ota_fail_why");
    if (why.length() == 0) {
        why = "crashed or reset before reaching the server";
    }
    int failures = 1;
    if (otaPrefGet("ota_bad") == pending) {
        failures = otaPrefGet("ota_bad_n").toInt() + 1;
    }
    otaPrefSet("ota_bad", pending);
    otaPrefSet("ota_bad_n", String(failures));
    otaPrefSet("ota_pending", "");
    otaPrefSet("ota_fail_why", "");
    otaQueueStatus("Rolled back from " + pending + " to " + FIRMWARE_VERSION + " - it " + why +
                   (failures >= OTA_MAX_TRIAL_FAILURES ? String(" (failed ") + failures + " times - not trying it again)"
                                                       : String(" (will try it once more)")));
}

void otaConfirmTrialIfPending()
{
    if (!g_otaTrial) {
        return;
    }
    g_otaTrial = false;
    esp_err_t err = esp_ota_mark_app_valid_cancel_rollback();
    if (err != ESP_OK) {
        logf("Couldn't confirm firmware %s (%s) - it may still be rolled back", FIRMWARE_VERSION, esp_err_to_name(err));
        return;
    }
    String from = otaPrefGet("ota_from");
    otaPrefSet("ota_pending", "");
    otaPrefSet("ota_from", "");
    otaPrefSet("ota_bad", "");
    otaPrefSet("ota_bad_n", "");
    otaQueueStatus("Updated to " + String(FIRMWARE_VERSION) + (from.length() ? " from " + from : String("")));
}

// Called from loop() right before deep sleep: a trial image that got through a whole wake without
// reaching the API is rolled back now (restarting into the previous firmware) rather than left for
// the bootloader to catch on the next boot - so the reason gets recorded.
void otaRollBackUnconfirmedTrial()
{
    if (!g_otaTrial) {
        return;
    }
    logf("Firmware %s didn't reach the server on its trial wake - rolling back to the previous firmware", FIRMWARE_VERSION);
    otaPrefSet("ota_fail_why", "didn't reach the server on its first wake");
    delay(200);
    esp_ota_mark_app_invalid_rollback_and_reboot();
    // Only returns if there's no valid previous image to go back to.
    logLine("No previous firmware to roll back to - keeping this one");
    g_otaTrial = false;
}

void otaReportStatusIfPending(const String &deviceId, const DeviceConfig &config)
{
    String status = otaPrefGet("ota_report");
    if (status.length() == 0) {
        return;
    }
    std::vector<HttpFormField> fields = {{"SerialNumber", deviceId}, {"Status", status}};
    String body;
    int code = postMultipartForm(g_apiConn, config.apiUrl, "Firmware/Status", fields, "", "", nullptr, body, 0,
                                 "image/jpeg", deviceSecretHeader());
    if (code == 200) {
        otaPrefSet("ota_report", "");
    } else {
        logf("Firmware status report failed (status %d) - will retry next sync", code);
    }
}

void otaRecordDownloadFailure()
{
    otaConsecutiveFailures++;
    int doublings = std::min(otaConsecutiveFailures - 1, 8);
    uint32_t backoffS = std::min((uint32_t)OTA_BACKOFF_BASE_S << doublings, (uint32_t)OTA_BACKOFF_MAX_S);
    otaRetryNotBeforeUtc = time(nullptr) + backoffS;
    logf("Firmware download failed %d time(s) in a row - next try in %u s", otaConsecutiveFailures, backoffS);
}

// GETs the target image over the shared API connection and streams it into the idle app partition,
// hashing as it goes. Returns true once the image is verified and set as the boot partition. Needs
// a Content-Length response (FirmwareController.Binary sends one) - it's how the download knows
// it's complete, and is checked against the expected size before anything is written.
bool otaDownloadAndInstall(const String &deviceId, const DeviceConfig &config)
{
    ParsedUrl api = parseApiUrl(config.apiUrl);
    String path = api.path;
    if (!path.endsWith("/")) {
        path += "/";
    }
    path += "Firmware/" + String(g_otaTarget.id) + "/Binary?serialNumber=" + deviceId;
    logf("GET %s://%s:%u%s", api.https ? "https" : "http", api.host.c_str(), api.port, path.c_str());

    Client *clientPtr = connectApiClient(g_apiConn, api);
    if (clientPtr == nullptr) {
        logf("Connection to %s:%u failed", api.host.c_str(), api.port);
        return false;
    }
    Client &client = *clientPtr;
    String head = "GET " + path + " HTTP/1.1\r\nHost: " + api.host + "\r\n" + deviceSecretHeader() + firmwareHeaders() +
                  "Connection: keep-alive\r\n\r\n";
    if (!clientWriteAll(client, head)) {
        closeApiConnection(g_apiConn);
        return false;
    }

    // Status line + headers.
    int statusCode = 0;
    long contentLength = -1;
    bool chunked = false;
    uint32_t start = millis();
    while ((client.connected() || client.available()) && millis() - start < 20000) {
        if (!client.available()) {
            delay(5);
            continue;
        }
        String line = client.readStringUntil('\n');
        if (line.startsWith("HTTP/1.1")) {
            statusCode = line.substring(9, 12).toInt();
        }
        String lower = line;
        lower.toLowerCase();
        if (lower.startsWith("content-length:")) {
            contentLength = lower.substring(15).toInt();
        }
        if (lower.startsWith("transfer-encoding:") && lower.indexOf("chunked") >= 0) {
            chunked = true;
        }
        if (line == "\r") {
            break;
        }
    }
    if (statusCode != 200 || chunked || contentLength != (long)g_otaTarget.size) {
        logf("Firmware download refused: status %d, %s %ld bytes (expected %u)", statusCode,
             chunked ? "chunked," : "length", contentLength, g_otaTarget.size);
        closeApiConnection(g_apiConn);   // body (if any) left unread - can't reuse the connection
        return false;
    }

    if (!Update.begin(g_otaTarget.size, U_FLASH)) {
        logf("Firmware update couldn't start: %s", Update.errorString());
        closeApiConnection(g_apiConn);
        return false;
    }

    mbedtls_sha256_context sha;
    mbedtls_sha256_init(&sha);
    mbedtls_sha256_starts(&sha, 0);

    static uint8_t buffer[4096];   // static - too big to want on the loop task's stack
    uint32_t received = 0;
    uint32_t lastDataMs = millis();
    uint32_t startMs = millis();
    int nextProgressPct = 25;
    bool ok = true;
    while (received < g_otaTarget.size) {
        size_t want = std::min((size_t)sizeof(buffer), (size_t)(g_otaTarget.size - received));
        int n = client.available() ? client.read(buffer, want) : 0;
        if (n > 0) {
            mbedtls_sha256_update(&sha, buffer, n);
            if (Update.write(buffer, n) != (size_t)n) {
                logf("Firmware flash write failed at %u bytes: %s", received, Update.errorString());
                ok = false;
                break;
            }
            received += n;
            lastDataMs = millis();
            int pct = (int)((uint64_t)received * 100 / g_otaTarget.size);
            if (pct >= nextProgressPct && received < g_otaTarget.size) {
                logf("Firmware download %d%% (%u of %u bytes)", pct, received, g_otaTarget.size);
                nextProgressPct += 25;
            }
            continue;
        }
        if (!client.connected() && !client.available()) {
            logf("Connection dropped after %u of %u firmware bytes", received, g_otaTarget.size);
            ok = false;
            break;
        }
        if (millis() - lastDataMs > OTA_IDLE_TIMEOUT_MS) {
            logf("Firmware download stalled after %u of %u bytes", received, g_otaTarget.size);
            ok = false;
            break;
        }
        delay(2);
    }

    uint8_t digest[32];
    mbedtls_sha256_finish(&sha, digest);
    mbedtls_sha256_free(&sha);

    if (!ok) {
        Update.abort();
        closeApiConnection(g_apiConn);
        return false;
    }
    float seconds = (millis() - startMs) / 1000.0f;
    logf("Firmware downloaded: %u bytes in %.1f s (%.1f KB/s)", received, seconds,
         seconds > 0 ? received / 1024.0f / seconds : 0.0f);

    char hex[65];
    for (int i = 0; i < 32; i++) {
        snprintf(hex + i * 2, 3, "%02x", digest[i]);
    }
    if (g_otaTarget.sha256 != hex) {
        logf("Firmware SHA-256 mismatch (got %s, expected %s) - discarding it", hex, g_otaTarget.sha256.c_str());
        Update.abort();
        return false;   // body fully read - the connection is still fine to reuse
    }
    if (!Update.end()) {
        logf("Firmware image rejected: %s", Update.errorString());
        return false;
    }
    return true;
}

// On a full sync, once the uploads are done: report any pending update outcome, then install the
// target firmware if there is one this board isn't running and conditions allow.
void otaUpdateIfDue(const String &deviceId, const DeviceConfig &config)
{
    if (!uplinkConnected()) {
        return;
    }
    otaReportStatusIfPending(deviceId, config);

    if (!g_otaTarget.seen) {
        return;
    }
    if (g_otaTarget.version.length() == 0) {
        if (otaPrefGet("ota_bad").length() > 0) {
            otaPrefSet("ota_bad", "");   // target cleared on the website - forget past failures
            otaPrefSet("ota_bad_n", "");
        }
        return;
    }
    if (g_otaTarget.version == FIRMWARE_VERSION) {
        return;
    }
    if (g_otaTrial) {
        return;   // a trial image doesn't chain straight into another update
    }
    if (otaPrefGet("ota_bad") == g_otaTarget.version && otaPrefGet("ota_bad_n").toInt() >= OTA_MAX_TRIAL_FAILURES) {
        logf("Not updating to %s - it failed its trial boot %d times on this board. Upload a new build, or clear "
             "the target, to reset this.", g_otaTarget.version.c_str(), OTA_MAX_TRIAL_FAILURES);
        return;
    }
    if (g_uplink == UPLINK_CELL && !g_otaTarget.allowOverCellular) {
        logf("Firmware %s waiting for WiFi - downloads over cellular are switched off for this device",
             g_otaTarget.version.c_str());
        return;
    }
    uint8_t batteryPercent = get_battery_percent(get_battery_voltage());
    if (batteryPercent < OTA_MIN_BATTERY_PERCENT) {
        logf("Firmware %s waiting - battery at %u%% (needs %d%%)", g_otaTarget.version.c_str(), batteryPercent,
             OTA_MIN_BATTERY_PERCENT);
        return;
    }
    time_t now = time(nullptr);
    if (otaRetryNotBeforeUtc != 0 && now < otaRetryNotBeforeUtc && otaRetryNotBeforeUtc - now <= OTA_BACKOFF_MAX_S) {
        return;   // backing off after a failed download - logged when it failed
    }
    const esp_partition_t *next = esp_ota_get_next_update_partition(nullptr);
    if (next == nullptr || g_otaTarget.size == 0 || g_otaTarget.size > next->size || g_otaTarget.sha256.length() != 64) {
        logf("Firmware %s can't be installed: %u bytes, slot %u bytes, hash %u chars", g_otaTarget.version.c_str(),
             g_otaTarget.size, next ? (unsigned)next->size : 0, (unsigned)g_otaTarget.sha256.length());
        return;
    }

    logf("Updating firmware %s -> %s (%u bytes over %s)", FIRMWARE_VERSION, g_otaTarget.version.c_str(),
         g_otaTarget.size, g_uplink == UPLINK_CELL ? "cellular" : "WiFi");
    if (!otaDownloadAndInstall(deviceId, config)) {
        otaRecordDownloadFailure();
        otaQueueStatus("Download of " + g_otaTarget.version + " failed - see the device log");
        otaReportStatusIfPending(deviceId, config);
        return;
    }
    otaConsecutiveFailures = 0;
    otaRetryNotBeforeUtc = 0;
    otaPrefSet("ota_pending", g_otaTarget.version);
    otaPrefSet("ota_from", FIRMWARE_VERSION);
    otaPrefSet("ota_fail_why", "");
    otaQueueStatus("Installed " + g_otaTarget.version + " - restarting into it for its trial boot");
    otaReportStatusIfPending(deviceId, config);
    g_otaRebootPending = true;
}

void runWakeCycle()
{
    // Turn on the camera power
    if (!setCameraPower(true)) {
        logLine("Failed to initialize Camera power chip!"); return;
    }

    // Initialize sd card
    if (!setupSD()) {
        logLine("Failed to initialize SD card! Please check SD card!"); return;
    }

    // Logged here (once SD/sdReady is up, see logLine()) rather than at the very top of setup() -
    // esp_reset_reason() itself doesn't need that, but landing this in envirocam.log rather than
    // only Serial is the whole point (see resetReasonName()'s comment). A brownout/watchdog/panic
    // reset happens before app code runs, so this is the only trace of *why* such a reset
    // happened - bootCount (RTC_DATA_ATTR) just tells us one occurred, via dropping back down.
    logf("Reset reason: %s", resetReasonName(esp_reset_reason()));
    if (irDriver.present()) {
        logf("IR board found (coil direction %s)", irDriver.reversed() ? "reversed" : "normal");
    }

    // Right after logging *that* a reset happened, and before anything else runs that could
    // itself panic - see checkAndLogCoreDump()'s comment for why a PANIC reset reason above
    // usually means there's a core dump sitting in flash worth pulling off now.
    checkAndLogCoreDump();

    // Before the setup AP window (which can run 180 s) - an orphaned modem has been draining the
    // battery since whatever reset left it on. See powerOffModemLeftRunning().
    powerOffModemLeftRunning();

    // Logs the running firmware, and notices a trial boot or a rolled-back update.
    otaCheckBootState();

#ifdef OTA_TEST_CRASH
    // Rollback test build only (see docs/ota-updates.md, "Testing rollback"): crashes on its trial
    // boot, before it can reach the server, so the bootloader has to go back to the previous
    // firmware. Gated on g_otaTrial so a USB-flashed copy of this build doesn't crash-loop.
    if (g_otaTrial) {
        logLine("OTA_TEST_CRASH build - crashing on purpose to test rollback");
        delay(200);
        volatile int *nowhere = nullptr;
        *nowhere = 42;
    }
#endif

    // Both before any sync attempt below - see CLOCK_SESSION_FILE / onClockSyncedThisWake().
    updateClockSession();
    noteWakeClockAnchor();

    // Reloaded fresh every boot - deep sleep doesn't preserve normal RAM - then refreshed
    // from the API response further down, once WiFi is up.
    deviceConfig = readDeviceConfig();

    // After config (the page shows it, and the camera init needs it) and before any sync attempt
    // - see maybeRunSetupApWindow()'s comment. Before readCounts() too, since the window writes a
    // telemetry record and its own updated counts.
    maybeRunSetupApWindow();

    // Kept up to date incrementally below rather than re-scanned from disk each wake,
    // since scanning directories with thousands of backlogged files gets slow
    TelemetryCounts counts = readCounts();

    // Deep sleep keeps the RTC running, so the clock usually survives between wake-ups.
    // Only reconnect to WiFi if the clock looks like it was reset by a power interruption
    // (i.e. it's now earlier than the last time we successfully synced), if it's been longer
    // than deviceConfig.autoSyncPeriodS since the last sync (to correct clock drift), or if a
    // previous cycle set FORCE_SYNC_FILE because the backlog was too big to clear in one sync
    // (see the "5x expected" checks in uploadPendingTelemetry()/uploadPendingImages(), and how
    // the flag gets set/cleared further down). This is also the only time telemetry/images
    // actually get uploaded (see uploadPendingTelemetry/uploadPendingImages's WiFi.status()
    // check) - so with cameraIntervalS shorter than autoSyncPeriodS, several captures can build
    // up between uploads. Support mode always needs a sync - the whole point is imagery/
    // telemetry flowing every cycle rather than waiting out the normal autoSyncPeriodS.
    time_t lastSyncTime = readLastSyncTime();
    time_t now = time(nullptr);

    // Reset per cycle - in support mode loop() calls runWakeCycle() repeatedly without a fresh
    // boot to clear it, and the modem/WiFi get torn down between cycles.
    g_uplink = UPLINK_NONE;

    // With sleepDuringNight enabled, computeSleepSeconds() only lets the device wake once an hour
    // through the night rather than every cameraIntervalS. Treat each of those overnight wakes as
    // needing a sync, so telemetry/config/OTA still round-trip every hour overnight instead of
    // waiting out autoSyncPeriodS - the capture itself still happens either way. Gated on a synced
    // clock (same as computeSleepSeconds()), since isOutsideWorkingHours() is only meaningful then.
    struct tm nightCheckTm;
    bool nightCheckin = deviceConfig.sleepDuringNight && localTimeIfSynced(&nightCheckTm)
                          && isOutsideWorkingHours(now, deviceConfig);

    // SYNC_EARLY_TOLERANCE_S: the sleep is sized to autoSyncPeriodS (see computeSleepSeconds()), so
    // a wake landing a second or two short of it must still count as due.
    bool syncPeriodDue = (lastSyncTime == 0) || (now < lastSyncTime) || (now - lastSyncTime + SYNC_EARLY_TOLERANCE_S >= (time_t)deviceConfig.autoSyncPeriodS);

    // Pulled forward onto a photo wake: the capture and sync schedules run separately, so with both
    // at 15 min a photo could sit on the card for up to 15 min until the next sync came due
    // (2026-12-21: 08:30:34 photo, 08:40:56 sync). If the sync would come due before the next
    // photo, do it now with this photo instead. A sync is never later than autoSyncPeriodS, only
    // earlier by up to one photo interval, and the newest photo goes up in the wake that takes it.
    // A sync due exactly at the next photo waits for it (the >), so a sync period that is a multiple
    // of the photo interval keeps its rate. Predicted from the clock before this wake's sync; the
    // capture decision further down is made again after it.
    bool syncPulledToCapture = !syncPeriodDue && deviceConfig.autoSyncPeriodS > 0 && captureDueNow()
                               && now - lastSyncTime + (time_t)effectiveCaptureIntervalS()
                                    > (time_t)deviceConfig.autoSyncPeriodS + SYNC_EARLY_TOLERANCE_S;

    bool needsSync = syncPeriodDue || syncPulledToCapture
                      || readForceSyncFlag() || deviceConfig.supportMode || nightCheckin
                      || g_otaTrial    // a trial firmware has to reach the API this wake to be kept
                      || adhocRequestPending != 0;   // picked up by an earlier wake - see adhocRequestPending

    // Between full syncs: just fetch config (see checkConfigOnly()) - no telemetry/image/log
    // uploads, which are most of a sync's airtime. Not at night: the hourly check-in is already
    // a full sync.
    // A remote setup-AP window that has run still needs acknowledging - see setupApAckPending.
    // So does a claim code typed on the setup page (see submitPendingClaim()) - an unclaimed camera
    // may have config checks off.
    bool claimPending = SD.exists(CLAIM_CODE_FILE);
    bool needsConfigCheck = !needsSync && !nightCheckin && (configCheckDue(now) || setupApAckPending != 0 || claimPending);

    // didConnectWiFi is really "reached the internet AND got synced time this cycle" - it gates
    // writeLastSyncTime()/the force-sync flag further down. WiFi is tried first; only if it can't associate do we spin up the modem's LTE
    // data path (see cellularConnect()). The actual uploads gate on g_uplink/uplinkConnected(),
    // not on this, so a connection with a failed time sync still drains the backlog.
    // Either uplink can be switched off from the setup AP page (see DeviceConfig::wifiEnabled).
    bool didConnectWiFi = false;
    if (needsSync || needsConfigCheck) {
        const char *why = !needsSync ? "Config check due"
                          : (syncPulledToCapture && !syncPeriodDue) ? "Sync due (brought forward to go with this photo)"
                          : "Sync due";
        bool wifiFailed = true;
        if (!deviceConfig.wifiEnabled) {
            logf("%s - WiFi disabled in setup, skipping it", why);
        } else {
            logf("%s, connecting to WiFi...", why);
            if (connectWiFiAndSyncTime()) {
                g_uplink = UPLINK_WIFI;
                didConnectWiFi = true;
                wifiFailed = false;
            } else if (WiFi.status() == WL_CONNECTED) {
                // Associated but the NTP sync failed - keep WiFi for the uploads (the backlog carries
                // its own capture timestamps), just don't treat the clock as freshly synced. No point
                // spinning up cellular here - the WiFi link itself is fine.
                g_uplink = UPLINK_WIFI;
                wifiFailed = false;
            }
        }
        if (wifiFailed) {
            if (!deviceConfig.cellularEnabled) {
                logLine(deviceConfig.wifiEnabled ? "Cellular disabled in setup - continuing offline"
                                                 : "WiFi and cellular both disabled in setup - continuing offline");
            } else if (cellularConnect(deviceConfig)) {
                g_uplink = UPLINK_CELL;
                didConnectWiFi = cellularSyncTime();
            }
        }
        // No network time from WiFi or cellular: as a last resort take it from GPS (a no-op if the
        // clock is already valid). This does NOT set didConnectWiFi - lastSyncTime must stay stale
        // so the next wake tries to sync/upload again.
        if (!didConnectWiFi) {
            gpsSyncTime(deviceConfig);
        }
        if (time(nullptr) < CLOCK_PLAUSIBLE_AFTER_EPOCH) {
            logf("Continuing without synced time - images go to " UNSYNCED_CAMERA_DIR "/%s until it is",
                 clockSessionDirName(clockSessionId).c_str());
        }
    } else {
        logLine("No sync or config check due, staying offline");
    }
    onClockSyncedThisWake();

    // Done straight away rather than with the uploads, so a changed cameraIntervalS etc. already
    // applies to this wake's capture decision below.
    // On a full sync too when there's a setup-AP window to acknowledge (see setupApAckPending) -
    // the sync's own uploads have no way to carry it.
    bool setupApAckThisWake = setupApAckPending != 0;   // for the log upload below
    // Before the config check, which closes the connection when it's done.
    if (claimPending) {
        submitPendingClaim(getDeviceId(), deviceConfig);
    }
    if (needsConfigCheck || setupApAckThisWake) {
        checkConfigOnly(getDeviceId(), deviceConfig);
    }

    // See adhocRequestPending - a request picked up just now by the config check, or by an earlier
    // wake. Takes its photo unless one is already waiting to upload, and uploads either way, even
    // on a config-check wake that would otherwise skip the uploads.
    bool adhocUploadThisWake = adhocRequestPending != 0;
    bool adhocCaptureThisWake = adhocUploadThisWake && adhocCapturedFor != adhocRequestPending;
    if (adhocCaptureThisWake) {
        if (adhocCaptureAttempts >= ADHOC_MAX_CAPTURE_ATTEMPTS) {
            logf("Ad-hoc capture request %u failed %d times - giving up on it",
                 (unsigned)adhocRequestPending, (int)adhocCaptureAttempts);
            adhocRequestFinished = adhocRequestPending;
            adhocRequestPending = 0;
            adhocCaptureThisWake = false;
            adhocUploadThisWake = false;
        } else {
            adhocCaptureAttempts++;
        }
    }

    // See setupCameraNightExposure() below - decided here, ahead of camera_config_t, because
    // xclk_freq_hz has to be picked before esp_camera_init() (it can't be changed afterwards
    // without a full re-init). deviceConfig.cameraModel is last boot's PID detection (or the
    // "OV5640" default before any detection has run) - good enough to avoid slowing an OV2640's
    // clock for no benefit (see setupCameraNightExposure()'s comment on why OV2640 can't use
    // this), without waiting on this boot's own detection which only happens after init.
    //
    // isNightForExposure() uses actual sunrise/sunset (deviceConfig.geoLat/geoLon, or Wellington
    // until a GPS fix lands) rather than daytimeStartsAtH/daytimeEndsAtH - those are a fixed
    // working-day schedule for computeSleepSeconds() (see isOutsideWorkingHours()), not sunlight,
    // and a fixed clock-hour boundary drifts against real dusk/dawn by up to a couple of hours
    // across the seasons - see isNightForExposure()'s comment for how that already bit this
    // firmware once.
    //
    // Skipped if maybeRunSetupApWindow() already brought the camera up this boot - see its comment
    // for why it isn't torn down and re-initialised here.
    //
    // Decided here, after the sync, since a first sync can move the clock a long way. A night
    // check-in always captures (that's what it's for - see computeSleepSeconds()). A sync-only
    // wake (see secondsUntilNextCapture()) never powers the camera up at all.
    //
    // An ad-hoc capture (see adhocRequestPending) that isn't also due on the schedule leaves the
    // schedule alone - the next scheduled photo still comes when it would have.
    bool scheduledCapture = nightCheckin || captureDueNow();
    bool captureThisWake = scheduledCapture || adhocCaptureThisWake;
    DatedPath datedPath;
    if (captureThisWake) {
        if (esp_camera_sensor_get() == nullptr && !initCamera(wantNightLongExposure())) {
            return;
        }

        if (adhocCaptureThisWake) {
            logf("Taking ad-hoc capture for request %u%s", (unsigned)adhocRequestPending,
                 scheduledCapture ? " (scheduled capture due anyway)" : "");
        }

        // See capturePhoto() - grabs the warmed-up frame, writes it to CAMERA_DIR, and schedules
        // nextCaptureDueMs off this capture's own timestamp for captureIfDueDuringUpload()/loop() to
        // use, in support mode.
        bool saved = false;
        datedPath = capturePhoto(counts, scheduledCapture, &saved);
        if (!scheduledCapture) {
            nextCaptureDueMs = millis() + secondsUntilNextCapture() * 1000UL;
        }
        if (adhocCaptureThisWake && saved) {
            adhocCapturedFor = adhocRequestPending;
        }
    } else {
        uint32_t untilCaptureS = secondsUntilNextCapture();
        logf("No capture due for %u s - sync-only wake", untilCaptureS);
        nextCaptureDueMs = millis() + untilCaptureS * 1000UL;
        datedPath = getDatedPath();
    }

    // Only actually powers on the modem and takes a fix once deviceConfig.geoIntervalS has
    // elapsed since the last one - see updateGeoLocationIfDue(). Checked here (after the photo,
    // before telemetry/uploads) so a freshly-updated position makes it into this cycle's Status
    // field below rather than waiting for the next wake.
    updateGeoLocationIfDue(deviceConfig);

    // Start-of-work record on capture and full-sync wakes only - a config-check-only (or plain)
    // wake still gets its shutdown record (see loop()), which is enough to track it, and frequent
    // config checks would otherwise double the telemetry volume for nothing.
    String deviceId = getDeviceId();
    if (captureThisWake || needsSync) {
        counts.pendingTelemetry++;
        String telemetryJson = buildTelemetryJson(getTelemetryTimestamp(), deviceId, get_battery_voltage(), get_solar_voltage(),
                                                   (uint32_t)(millis() / 1000),
                                                   deviceConfig.geoLat, deviceConfig.geoLon, deviceConfig.geoTimeRecorded, counts);
        writeTelemetryFile(datedPath, telemetryJson);
    }

    // Ahead of both uploads so whatever it re-files goes out this same cycle. The repeat
    // onClockSyncedThisWake() is cheap insurance in case anything after the sync block above
    // (e.g. updateGeoLocationIfDue()) ever sets the clock too.
    onClockSyncedThisWake();
    reconcileUnsyncedCaptures(counts);

    // Uploads only on a full sync - a config-check wake has the uplink up too, but its whole point
    // is to skip this. Except for an ad-hoc request, whose whole point is the upload.
    bool uploadThisWake = needsSync || adhocUploadThisWake;
    bool telemetryBacklogExcessive = uploadThisWake && uploadPendingTelemetry(deviceId, counts, deviceConfig, nightCheckin);

    // (There used to be second and third snapshots here, after the telemetry and image uploads.
    // Replaced by one shutdown record written right before deep sleep - see loop() - whose
    // uptimeSeconds covers the whole wake, including the upload and teardown time these missed.)

    bool imagesBacklogExcessive = uploadThisWake && uploadPendingImages(deviceId, counts, deviceConfig, nightCheckin);

    // Pushes any core dump (see checkAndLogCoreDump()) and any not-yet-sent log lines - including
    // this cycle's telemetry record and everything else logged so far - up to the API
    // while the uplink is still open, right before it gets torn down below. Deliberately after all
    // the telemetry/image upload work above rather than before it: those are the reason this
    // firmware exists, log delivery is a debugging nicety that shouldn't delay or crowd them out.
    //
    // Checked once here and passed to both, rather than each calling uplinkConnected() itself -
    // see uploadPendingLogs()'s comment on its uplinkIsUp parameter for why: on cellular that call
    // is two live AT round trips, and this is already the third/fourth time in this cycle
    // something would otherwise independently re-verify the exact same connection.
    //
    // Also after a remote request from the website (an ad-hoc capture, or acknowledging a setup-AP
    // window - see adhocRequestPending/setupApAckPending), even on a config-check wake, so whoever
    // asked can read how it went straight away rather than at the next full sync.
    if (needsSync || adhocUploadThisWake || setupApAckThisWake) {
        bool uplinkIsUp = uplinkConnected();
        uploadPendingCoreDumps(deviceId, deviceConfig, uplinkIsUp);
        uploadPendingLogs(deviceId, deviceConfig, uplinkIsUp);

        // Last of the uploads: an update download is the biggest single transfer, and is the
        // one thing here that can wait for a later sync.
        if (needsSync) {
            otaUpdateIfDue(deviceId, deviceConfig);
        }
    }

    // See the comment by needsSync above. FORCE_SYNC_FILE set here means next boot resyncs
    // regardless of autoSyncPeriodS; cleared once a cycle finally gets through without either
    // upload reporting an excessive backlog, whether or not it was actually set (harmless either
    // way - see clearForceSyncFlag()).
    // needsSync: a config-check wake's connection must not count as a sync, or it would keep
    // pushing the next real one back.
    if (didConnectWiFi && needsSync) {
        if (telemetryBacklogExcessive || imagesBacklogExcessive) {
            setForceSyncFlag();
            logLine("Backlog well beyond what's expected per sync - flagged to sync again next boot regardless of autoSyncPeriodS");
        } else {
            clearForceSyncFlag();
            writeLastSyncTime(time(nullptr));
        }
    }

    writeCounts(counts);

    // Power the modem down - it may have been brought up for GPS (updateGeoLocationIfDue) and/or
    // the cellular uplink (cellularConnect). No-op if it was never powered on this cycle. It's a
    // separate power domain from the ESP32, so skipping this leaves it draining through deep sleep.
    // Last thing over the uplink, so it sees the revision from any config response this wake.
    syncNetworkConfig(getDeviceId(), deviceConfig);
    g_serverNetworkRevision = -1;

    // Teardown timing (added 2026-12-03): on esp32 3's cellular config-check wakes, ~8 s of a
    // ~20 s wake went between the last upload and sleep with nothing logged. One line per
    // teardown splits it up, to decide whether the socket close / NETCLOSE before AT+CPOF (which
    // detaches from the network itself) can be skipped.
    bool cellTeardown = (g_uplink == UPLINK_CELL);
    uint32_t teardownStartMs = millis();

    // The one close for the shared connection (see g_apiConn) - before the modem goes down.
    closeApiConnection(g_apiConn);
    uint32_t closedMs = millis();

    // Unwedge the AT channel first (see modemRecoverAtChannel()) - otherwise a stalled upload's
    // pending send prompt swallows NETCLOSE and gprsDisconnect() burns its full 60s timeout.
    if (g_uplink == UPLINK_CELL && modemRecoverAtChannel()) {
        modem.gprsDisconnect();
    }
    uint32_t netClosedMs = millis();
    modemPowerOff();
    uint32_t endMs = millis();

    if (cellTeardown || g_modemCpofAckMs || g_modemCpofSilentMs) {
        logf("Teardown timing: connection close %lu ms, NETCLOSE %lu ms, modem power-off %lu ms "
             "(CPOF ack %lu ms, then silent after %lu ms) - total %lu ms",
             (unsigned long)(closedMs - teardownStartMs), (unsigned long)(netClosedMs - closedMs),
             (unsigned long)(endMs - netClosedMs), (unsigned long)g_modemCpofAckMs,
             (unsigned long)g_modemCpofSilentMs, (unsigned long)(endMs - teardownStartMs));
    }
    g_modemCpofAckMs = 0;
    g_modemCpofSilentMs = 0;
}

// Escapes text for safe inclusion in buildStatusHtml()'s markup/attribute values - an SSID can
// legitimately contain quotes, '<' or '&'.
String htmlEscape(const String &text)
{
    String out;
    out.reserve(text.length());
    for (char c : text) {
        switch (c) {
            case '&': out += "&amp;"; break;
            case '<': out += "&lt;"; break;
            case '>': out += "&gt;"; break;
            case '"': out += "&quot;"; break;
            case '\'': out += "&#39;"; break;
            default: out += c;
        }
    }
    return out;
}

// The page runSetupApWindow() serves at "/" - just enough for an installer to tell the camera's
// actually working: battery/solar, GPS fix, whether this boot could reach the internet at all,
// and the backlog - without needing any of that to actually have gone anywhere yet.
// windowRemainingS is how long until runSetupApWindow() closes the AP and this boot goes on to
// deep sleep - purely to drive the on-page countdown below, counted down client-side from there
// rather than re-polled, so it doesn't need another request to the device to stay accurate.
String buildStatusHtml(uint32_t windowRemainingS)
{
    TelemetryCounts counts = readCounts();
    uint16_t batteryMv = get_battery_voltage();

    // The viewport tag matters more than the font-size below - without it iOS Safari renders at
    // desktop width and shrinks the whole page to fit, which would undo any font-size increase.
    // charset matters: without it phones decoded UTF-8 network names as Windows-1252 (an iPhone's
    // curly apostrophe showed as "â€™"), and re-saving the form would have stored that garbage.
    String html = "<html><head><meta charset=\"utf-8\"><title>EnviroCam Status</title>"
                  "<meta name=\"viewport\" content=\"width=device-width, initial-scale=1\">"
                  "<style>body{font-size:1.4em}</style>"
                  "</head><body>";
    html += "<h1>EnviroCam " + getDeviceId() + "</h1>";
    html += "<p>Firmware " FIRMWARE_VERSION "</p>";
    // Live view: the <img> re-requests "/frame" (one JPEG per request - see runSetupApWindow())
    // SETUP_AP_STREAM_FRAME_INTERVAL_MS after each one loads. Deliberately not a continuous
    // multipart/x-mixed-replace stream, as it used to be: WebServer handles one client at a time
    // and a stream handler never returns while a browser is watching, so /settime and /wifi sat
    // queued behind it until the window closed - and browsers (Firefox especially) don't reliably
    // drop the stream connection when the <img> src is swapped out to make way. One short request
    // per frame lets those POSTs slot in between frames instead.
    html += "<img id=\"stream\" src=\"/frame\" style=\"max-width:100%\"><br>";
    html += "<script>(function(){var img=document.getElementById('stream');"
            "function load(delay){setTimeout(function(){img.src='/frame?'+Date.now();},delay);}"
            "img.onload=function(){load(" + String(SETUP_AP_STREAM_FRAME_INTERVAL_MS) + ");};"
            "img.onerror=function(){load(1000);};})();</script>";
    html += "<p>Setup window closes (and this boot goes to sleep) in <span id=\"countdown\">" +
            String(windowRemainingS) + "</span>s</p>";
    html += "<script>var t=" + String(windowRemainingS) + ";setInterval(function(){"
            "t=Math.max(0,t-1);document.getElementById('countdown').textContent=t;"
            "},1000);</script>";
    // See the "/close" handler.
    html += "<p>" + (setupApWindowsLeft > 0
                ? "It opens again on the next " + String(setupApWindowsLeft) + " wake(s) unless you close it now."
                : String("This is the last setup window until the camera is next powered on or reset.")) + "<br>";
    html += "<button id=\"closeSetup\" style=\"font-size:1em\">Finished - close setup</button>";
    html += " <span id=\"closeResult\"></span></p>";
    html += "<script>document.getElementById('closeSetup').onclick=function(){"
            "if(!confirm('Close the setup hotspot? It will not come back until the camera is powered off and on (or reset).'))return;"
            "post('/close',null,'closeResult');};</script>";

    // Infrared - see startIrTest() and the "/irswap" handler. Up here to be next to the live view.
    if (irDriver.present()) {
        html += "<p>Infrared: " + htmlEscape(irStatusText()) + "<br>"
                "<button id=\"irTest\" style=\"font-size:1em\">Test IR (30 s)</button> "
                "<button id=\"irOff\" style=\"font-size:1em\">IR off</button> "
                "<button id=\"irSwap\" style=\"font-size:1em\">Swap day/night</button> <span id=\"irResult\"></span><br>"
                "<small>The test shows where the LEDs point and any glare from the window, not how bright night photos "
                "will be. Don't look into the LEDs up close. Swap day/night if normal daylight colours look pink or purple "
                "above, or the test view is dark.</small></p>";
        html += "<script>document.getElementById('irTest').onclick=function(){"
                "var b=new URLSearchParams();b.append('on','1');post('/irtest',b,'irResult');};"
                "document.getElementById('irOff').onclick=function(){"
                "var b=new URLSearchParams();b.append('on','0');post('/irtest',b,'irResult');};"
                "document.getElementById('irSwap').onclick=function(){post('/irswap',null,'irResult');};</script>";
    }

    // Lets the installer set the clock from their phone (see the "/settime" handler in
    // runSetupApWindow()) - the only way to get a real time onto a unit with no WiFi/LTE/GPS
    // reach. Date.now() is UTC epoch ms whatever the phone's own timezone, matching the device
    // clock. The drift readout compares against the device clock as of this page being rendered.
    html += "<script>function post(url,body,resultId){"
            "var r=document.getElementById(resultId);r.textContent='Saving...';"
            "fetch(url,{method:'POST',body:body})"
            ".then(function(x){return x.text();}).then(function(t){r.textContent=t;})"
            ".catch(function(e){r.textContent='Failed: '+e;});}</script>";

    time_t deviceNow = time(nullptr);
    bool clockSet = deviceNow >= CLOCK_PLAUSIBLE_AFTER_EPOCH;
    html += "<p>Device clock: " + (clockSet ? getISO8601Timestamp() + " UTC <span id=\"drift\"></span>" : String("<b>not set</b>")) + "<br>";
    html += "<button id=\"settime\" style=\"font-size:1em\">" + String(clockSet ? "Re-set" : "Set") + " clock from this phone</button>";
    html += " <span id=\"settimeResult\"></span></p>";
    html += "<script>var dev=" + String((long)deviceNow) + ",clockSet=" + String(clockSet ? "true" : "false") + ";"
            "if(clockSet){document.getElementById('drift').textContent='(phone differs by '+Math.round(Date.now()/1000-dev)+'s)';}"
            "document.getElementById('settime').onclick=function(){"
            "if(clockSet&&!confirm('Device clock is already set. Replace it with this phone\\'s time?'))return;"
            "post('/settime?epoch_ms='+Date.now(),null,'settimeResult');};</script>";

    // Camera location from the installer's phone - see the "/setlocation" handler. Browsers only
    // hand out the phone's GPS position to HTTPS pages, and this one is plain HTTP on the AP, so
    // the button usually can't work: it says so and falls back to pasting coordinates copied
    // from the phone's maps app (accepts "lat, lon" with a comma or a space, e.g. as Google Maps
    // copies them). The button is kept for any browser that does allow it.
    bool locationSet = !(deviceConfig.geoLat == 0 && deviceConfig.geoLon == 0);
    html += "<p>Camera location: " + (locationSet
                ? String(deviceConfig.geoLat, 6) + ", " + String(deviceConfig.geoLon, 6) + " (recorded " +
                  (deviceConfig.geoTimeRecorded.length() ? deviceConfig.geoTimeRecorded : String("at unknown time")) + ")"
                : String("<b>not set</b> (sunrise/sunset uses Wellington)")) + "<br>";
    // Point the installer at the site's HTTPS /locate page, which CAN read the phone's GPS and
    // copies it in the format the paste box takes. Base = apiUrl minus its path (e.g. "/api/").
    {
        ParsedUrl api = parseApiUrl(deviceConfig.apiUrl);
        bool defaultPort = api.port == (api.https ? 443 : 80);
        String locateUrl = String(api.https ? "https://" : "http://") + api.host +
                           (defaultPort ? String("") : ":" + String(api.port)) + "/locate";
        html += "<small>Tip: before joining this hotspot, open <b>" + htmlEscape(locateUrl) +
                "</b> on your phone to copy its location, then paste it below.</small><br>";
    }
    html += "<button id=\"locPhone\" style=\"font-size:1em\">Use this phone's location</button><br>"
            "<input id=\"locText\" placeholder=\"or paste coordinates, e.g. -41.2865, 174.7762\" "
            "style=\"font-size:1em;width:100%;max-width:22em\"><br>"
            "<button id=\"locSave\" style=\"font-size:1em\">Save pasted location</button>"
            " <span id=\"locResult\"></span></p>";
    html += "<script>var locSet=" + String(locationSet ? "true" : "false") + ";"
            "function sendLoc(lat,lon,acc){"
            "if(locSet&&!confirm('Replace the location already saved on this camera?'))return;"
            "var b=new URLSearchParams();b.append('lat',lat);b.append('lon',lon);"
            "if(acc!=null)b.append('accuracy',acc);b.append('epoch_ms',Date.now());"
            "post('/setlocation',b,'locResult');}"
            "document.getElementById('locPhone').onclick=function(){"
            "var r=document.getElementById('locResult');"
            "if(!window.isSecureContext||!navigator.geolocation){"
            "r.textContent='This phone will not share its location with this page (it is not HTTPS). "
            "Open your maps app, drop a pin where the camera is, copy its coordinates and paste them below.';return;}"
            "r.textContent='Getting location...';"
            "navigator.geolocation.getCurrentPosition(function(p){"
            "sendLoc(p.coords.latitude,p.coords.longitude,Math.round(p.coords.accuracy));},"
            "function(e){r.textContent='Could not get location ('+e.message+') - paste coordinates instead.';},"
            "{enableHighAccuracy:true,timeout:20000,maximumAge:0});};"
            "document.getElementById('locSave').onclick=function(){"
            "var m=document.getElementById('locText').value.match(/(-?\\d+(?:\\.\\d+)?)\\s*[,\\s]\\s*(-?\\d+(?:\\.\\d+)?)/);"
            "if(!m){document.getElementById('locResult').textContent='Enter latitude then longitude, e.g. -41.2865, 174.7762';return;}"
            "sendLoc(m[1],m[2],null);};</script>";

    // Server-managed settings - see the "/settings" handler. Unlike the uplink flags below these
    // ARE in the API's Device row, so a local edit only lasts until the next successful sync,
    // when the server's values come back and win (see applyDeviceConfigFromApiResponse()).
    String irModeSelect;
    if (irDriver.present()) {
        irModeSelect = "<label>Infrared: <select id=\"setIr\" style=\"font-size:1em\">";
        for (const auto &option : {std::make_pair("auto", "At night"), std::make_pair("off", "Off"),
                                   std::make_pair("night", "Always (testing)")}) {
            irModeSelect += String("<option value=\"") + option.first + "\"" + (deviceConfig.irMode == option.first ? " selected" : "") +
                            ">" + option.second + "</option>";
        }
        irModeSelect += "</select></label><br><label><input type=\"checkbox\" id=\"setIrColour\"" + String(deviceConfig.irColour ? " checked" : "") +
                        "> Keep infrared photos in colour (false colours, not greyscale)</label><br>";
    }
    html += "<p>Settings <small>(the server's values replace these at the next successful sync)</small><br>"
            "<label>Camera interval (s): <input id=\"setCam\" type=\"number\" min=\"10\" max=\"86400\" style=\"font-size:1em;width:7em\" value=\"" +
            String(deviceConfig.cameraIntervalS) + "\"></label> <small id=\"setCamH\"></small><br>"
            "<label>Auto sync period (s): <input id=\"setSync\" type=\"number\" min=\"60\" max=\"604800\" style=\"font-size:1em;width:7em\" value=\"" +
            String(deviceConfig.autoSyncPeriodS) + "\"></label> <small id=\"setSyncH\"></small><br>"
            "<label>Config check interval (s, 0 = off): <input id=\"setCfg\" type=\"number\" min=\"0\" max=\"86400\" style=\"font-size:1em;width:7em\" value=\"" +
            String(deviceConfig.configCheckIntervalS) + "\"></label> <small id=\"setCfgH\"></small><br>"
            "<label><input type=\"checkbox\" id=\"setSupport\"" + String(deviceConfig.supportMode ? " checked" : "") +
            "> Support mode (stay awake, sync every cycle - drains the battery)</label><br>" +
            irModeSelect +
            "<label>API URL:<br><input id=\"setApi\" style=\"font-size:1em;width:100%;max-width:22em\" value=\"" +
            htmlEscape(deviceConfig.apiUrl) + "\"></label><br>"
            "<button id=\"setSave\" style=\"font-size:1em\">Save settings</button> <span id=\"setResult\"></span></p>";
    html += "<script>function hms(v){v=+v||0;var h=Math.floor(v/3600),m=Math.floor(v%3600/60),s=v%60;"
            "return '= '+(h?h+'h ':'')+(m?m+'m ':'')+(s||(!h&&!m)?s+'s':'');}"
            "['setCam','setSync','setCfg'].forEach(function(id){var i=document.getElementById(id),o=document.getElementById(id+'H');"
            "var f=function(){o.textContent=hms(i.value);};i.oninput=f;f();});"
            "document.getElementById('setSave').onclick=function(){"
            "var b=new URLSearchParams();"
            "b.append('cameraIntervalS',document.getElementById('setCam').value);"
            "b.append('autoSyncPeriodS',document.getElementById('setSync').value);"
            "b.append('configCheckIntervalS',document.getElementById('setCfg').value);"
            "b.append('supportMode',document.getElementById('setSupport').checked?'1':'0');"
            "b.append('apiUrl',document.getElementById('setApi').value.trim());"
            "var ir=document.getElementById('setIr');if(ir){b.append('irMode',ir.value);b.append('irColour',document.getElementById('setIrColour').checked?'1':'0');}"
            "post('/settings',b,'setResult');};</script>";

    // Uplink on/off - see DeviceConfig::wifiEnabled and the "/uplinks" handler. Both off is
    // allowed but has to be confirmed, and the page shouts about it while it's the saved state.
    bool cellularBuilt = CELLULAR_UPLINK_ENABLED;
    if (!deviceConfig.wifiEnabled && !(deviceConfig.cellularEnabled && cellularBuilt)) {
        html += "<p style=\"color:#b00\"><b>Warning: no uplink enabled - this camera will not connect or upload. "
                "Images are kept on the SD card until an uplink is re-enabled here.</b></p>";
    }
    html += "<p>Uplinks:<br>"
            "<label><input type=\"checkbox\" id=\"upWifi\"" + String(deviceConfig.wifiEnabled ? " checked" : "") + "> WiFi</label><br>"
            "<label><input type=\"checkbox\" id=\"upCell\"" + String(deviceConfig.cellularEnabled && cellularBuilt ? " checked" : "") +
            String(cellularBuilt ? "" : " disabled") + "> Cellular (LTE)" +
            String(cellularBuilt ? " - used when WiFi is off or fails" : " - not available in this firmware build") + "</label><br>"
            "<button id=\"upSave\" style=\"font-size:1em\">Save uplinks</button> <span id=\"upResult\"></span></p>";
    html += "<script>document.getElementById('upSave').onclick=function(){"
            "var w=document.getElementById('upWifi').checked,c=document.getElementById('upCell');"
            "var cOn=c.checked&&!c.disabled;"
            "if(!w&&!cOn&&!confirm('With WiFi and cellular both off this camera will NOT connect or upload anything "
            "(images stay on the SD card) until you come back and turn one on here. Save anyway?'))return;"
            "var b=new URLSearchParams();b.append('wifi',w?'1':'0');b.append('cellular',c.checked?'1':'0');"
            "post('/uplinks',b,'upResult');};</script>";

    // WiFi network override - see readWifiCredentials()/the "/wifi" handler. The current password
    // is never sent back out to the page; saving always takes whatever's in the password box
    // (blank = open network). Takes effect from the next wake's connection attempt.
    String wifiSsid, wifiPassword;
    bool wifiFromSd = readWifiCredentials(wifiSsid, wifiPassword);
    html += "<p>WiFi network: " + htmlEscape(wifiSsid) + " (" + String(wifiFromSd ? "set on device" : "built-in") + ")<br>"
            "<input id=\"wifiSsid\" placeholder=\"Network name\" maxlength=\"32\" style=\"font-size:1em\" value=\"" + htmlEscape(wifiSsid) + "\"><br>"
            "<input id=\"wifiPass\" type=\"password\" placeholder=\"Password (blank if open)\" maxlength=\"64\" style=\"font-size:1em\"><br>"
            "<button id=\"wifiScan\" style=\"font-size:1em\">Find networks</button> "
            "<button id=\"wifiSave\" style=\"font-size:1em\">Save WiFi</button>";
    if (wifiFromSd) {
        html += " <button id=\"wifiReset\" style=\"font-size:1em\">Use built-in network</button>";
    }
    html += " <span id=\"wifiResult\"></span></p>";
    // "Find networks" (see the "/scan" handler) lists what the radio can see - tap one to fill in
    // the name exactly, rather than typing it (an iPhone's "Leigh's iPhone" uses a curly U+2019
    // apostrophe that's easy to get wrong). Remembers whether the picked network is secured, so
    // saving one of those with no password gets a firmer warning.
    html += "<div id=\"wifiList\"></div>";
    html += "<script>var wifiSecured=null;"
            "document.getElementById('wifiScan').onclick=function(){"
            "var l=document.getElementById('wifiList');l.textContent='Scanning (your phone may drop off for a few seconds)...';"
            "fetch('/scan').then(function(x){return x.json();}).then(function(nets){"
            "l.textContent='';nets.sort(function(a,b){return b.rssi-a.rssi;});if(!nets.length){l.textContent='No 2.4 GHz networks found. iPhone hotspot: open Settings > Personal Hotspot and turn on Maximize Compatibility.';return;}"
            "var p=document.createElement('p');p.textContent='Tap a network (2.4 GHz only - on an iPhone hotspot turn on Maximize Compatibility). '"
            "+'\"Seen earlier\" networks were visible when this setup window opened but not now - an iPhone hides its own hotspot while it is connected to this camera.';l.appendChild(p);"
            "nets.forEach(function(n){var b=document.createElement('button');b.style.cssText='display:block;font-size:1em;margin:2px 0;text-align:left';"
            "b.textContent=(n.secure?'\\uD83D\\uDD12 ':'')+n.ssid+'  ('+n.rssi+' dBm'+(n.now?'':', seen earlier')+')';"
            "b.onclick=function(){document.getElementById('wifiSsid').value=n.ssid;wifiSecured=n.secure;document.getElementById('wifiPass').focus();};l.appendChild(b);});"
            "}).catch(function(e){l.textContent='Scan failed: '+e;});};"
            "document.getElementById('wifiSave').onclick=function(){"
            "var s=document.getElementById('wifiSsid').value,pw=document.getElementById('wifiPass').value;"
            "if(!pw){if(wifiSecured===true){if(!confirm('\"'+s+'\" needs a password, but none was entered - it will NOT connect. Save anyway?'))return;}"
            "else if(!confirm('No password entered - save as an open network? (iPhone hotspots and most home networks need one.)'))return;}"
            "var b=new URLSearchParams();b.append('ssid',s);"
            "b.append('password',pw);post('/wifi',b,'wifiResult');};"
            "var wr=document.getElementById('wifiReset');if(wr){wr.onclick=function(){"
            "if(!confirm('Forget the WiFi network set on this device and go back to the built-in one?'))return;"
            "var b=new URLSearchParams();b.append('reset','1');post('/wifi',b,'wifiResult');};}</script>";

    // Claim code - see submitPendingClaim(). The page shows the waiting code in full (whoever is
    // on this page typed it); only the uploaded log masks it.
    String pendingClaim = readPendingClaimCode();
    String lastClaimResult = readSmallSdFile(CLAIM_RESULT_FILE);
    html += "<h2>Add to EnviroEyes</h2><p>";
    if (pendingClaim.length()) {
        html += "Code " + displayClaimCode(pendingClaim) + " is saved - the camera sends it on its next connection "
                "(straight after this window if WiFi or cellular works here).<br>";
    } else if (lastClaimResult.length()) {
        html += htmlEscape(lastClaimResult) + "<br>";
    }
    html += "Get a code from the team or site page on the EnviroEyes website, then enter it here.<br>"
            "<input id=\"claimCode\" placeholder=\"XXXX-XXXX\" maxlength=\"12\" autocapitalize=\"characters\" "
            "autocomplete=\"off\" autocorrect=\"off\" spellcheck=\"false\" style=\"font-size:1em;font-family:monospace;letter-spacing:0.1em\"> "
            "<button id=\"claimSave\" style=\"font-size:1em\">Save code</button>";
    if (pendingClaim.length()) {
        html += " <button id=\"claimClear\" style=\"font-size:1em\">Remove code</button>";
    }
    html += " <span id=\"claimResult\"></span></p>";
    html += "<script>document.getElementById('claimSave').onclick=function(){"
            "var b=new URLSearchParams();b.append('code',document.getElementById('claimCode').value);post('/claim',b,'claimResult');};"
            "var cc=document.getElementById('claimClear');if(cc){cc.onclick=function(){"
            "var b=new URLSearchParams();b.append('clear','1');post('/claim',b,'claimResult');};}</script>";

    html += "<ul>";
    html += "<li>Boot number: " + String(bootCount) + "</li>";
    html += "<li>Uptime: " + String(millis() / 1000) + "s</li>";
    html += "<li>Battery: " + String(batteryMv) + "mV (" + String(get_battery_percent(batteryMv)) + "%)</li>";
    html += "<li>Solar: " + String(get_solar_voltage()) + "mV</li>";
    html += "<li>Automatic GPS position checks: " + (deviceConfig.geoIntervalS == 0
                ? String("off") : "every " + String(deviceConfig.geoIntervalS) + "s") + "</li>";
    // The page now runs before this boot's own sync/capture (see maybeRunSetupApWindow()), so this
    // shows the last time any earlier boot got through, from LAST_SYNC_FILE.
    time_t lastSync = readLastSyncTime();
    String lastSyncText = "never";
    if (lastSync > 0) {
        struct tm lastSyncTm;
        gmtime_r(&lastSync, &lastSyncTm);
        char buf[25];
        strftime(buf, sizeof(buf), "%Y-%m-%dT%H:%M:%SZ", &lastSyncTm);
        lastSyncText = buf;
    }
    html += "<li>Last successful sync (internet + time): " + lastSyncText + "</li>";
    html += "<li>Pending images: " + String(counts.pendingImages) + "</li>";
    html += "<li>Pending telemetry: " + String(counts.pendingTelemetry) + "</li>";
    html += "</ul></body></html>";
    return html;
}

// Networks seen during this setup window. Kept across scans because an iPhone turns its WiFi
// hotspot off while it's joined to another network - this one - so a scan made from the page can
// never see the very hotspot the installer is trying to use. The scan started as the window opens
// (before the phone joins) catches it.
struct SetupScanNet {
    String ssid;
    int32_t rssi;
    bool secure;
    bool seenInLatest;
};
std::vector<SetupScanNet> setupScanCache;

// Merges a finished scan's results (n = scanNetworks()/scanComplete() result; nothing happens
// for a negative "still running"/"failed" value) into setupScanCache and frees them. latest:
// mark only these as "seen now" (a scan the page asked for).
void setupScanCollect(int n, bool latest)
{
    if (n < 0) {
        return;
    }
    if (latest) {
        for (SetupScanNet &net : setupScanCache) {
            net.seenInLatest = false;
        }
    }
    for (int i = 0; i < n; i++) {
        String name = WiFi.SSID(i);
        if (name.length() == 0) {
            continue;   // hidden network
        }
        int32_t rssi = WiFi.RSSI(i);
        bool secure = WiFi.encryptionType(i) != WIFI_AUTH_OPEN;
        auto it = std::find_if(setupScanCache.begin(), setupScanCache.end(),
                               [&name](const SetupScanNet &net) { return net.ssid == name; });
        if (it == setupScanCache.end()) {
            setupScanCache.push_back({name, rssi, secure, latest});
        } else {
            if (latest && !it->seenInLatest) {
                it->rssi = rssi;   // first sighting in this scan - replace the old reading
            } else {
                it->rssi = std::max(it->rssi, rssi);
            }
            it->secure = secure;
            it->seenInLatest = it->seenInLatest || latest;
        }
    }
    WiFi.scanDelete();
}

// The setup page's "Test IR": the live view as the camera sees it at night - filter aside, LEDs lit,
// greyscale (unless irColour) - to aim the LEDs and spot glare off the enclosure window. Uses the sensor's own auto
// exposure rather than meterIrExposure(), which is far too slow for a live view, so it shows aim and
// evenness, not how bright a night photo will be. Always ends by itself after IR_TEST_MAX_MS.
#define IR_TEST_MAX_MS 30000
bool irTestOn = false;
uint32_t irTestStartedMs = 0;
int irTestSavedExposure = -1;   // the manual exposure to put back (raw register), -1 = was automatic

void stopIrTest()
{
    if (!irTestOn) {
        return;
    }
    irTestOn = false;
    if (!irDriver.allOff()) {
        logLine("IR test: LEDs FAILED to switch off");
    }
    sensor_t *sensor = esp_camera_sensor_get();
    if (sensor) {
        sensor->set_special_effect(sensor, 0);
        if (irTestSavedExposure >= 0) {
            sensor->set_exposure_ctrl(sensor, 0);
            sensor->set_reg(sensor, 0x3500, 0x0FFFFF, irTestSavedExposure);
            if (sensor->get_reg(sensor, 0x3500, 0x0FFFFF) != irTestSavedExposure) {
                logLine("IR test: couldn't put the night exposure back - this boot's photo may be too dark or bright");
            }
        }
    }
    ensureIrFilter(IrFilter::Day);
    logLine("IR test off");
}

// Returns what to tell the installer. Starting again while it's on restarts the 30 s.
String startIrTest()
{
    ensureIrFilter(IrFilter::Night);   // switches the LEDs off if it has to move
    if (!irDriver.ledsOn()) {
        irDriver.allOff();
        return "Failed - the IR board didn't respond";
    }
    irTestStartedMs = millis();
    if (!irTestOn) {
        irTestOn = true;
        irTestSavedExposure = -1;
        sensor_t *sensor = esp_camera_sensor_get();
        if (sensor) {
            sensor->set_special_effect(sensor, deviceConfig.irColour ? 0 : 2);
            // Manual if the camera was started for a night photo - see setupCameraNightExposure().
            if (!sensor->status.aec && sensor->id.PID == OV5640_PID) {
                irTestSavedExposure = sensor->get_reg(sensor, 0x3500, 0x0FFFFF);
                sensor->set_exposure_ctrl(sensor, 1);
            }
        }
    }
    delay(10);
    bool fault = irDriver.fault();
    logf("IR test on%s", fault ? " - driver reports a FAULT" : "");
    return fault ? "LEDs on, but the driver reports a fault - check the LED wiring" : "LEDs on for 30 s";
}

// A temporary local WiFi hotspot + the status page above - entirely offline, no cellular or
// internet WiFi required - so an installer can confirm the camera's working right where they're
// standing. See SETUP_AP_* and the comment on setup()'s call to this. Runs for
// SETUP_AP_WINDOW_MS then returns to maybeRunSetupApWindow(), which tears the AP down and
// lets runWakeCycle() carry on with this boot's normal sync/capture/upload.
void runSetupApWindow()
{
    // Dropped to a much lighter resolution for this preview - the QSXGA frames runWakeCycle()
    // captures for real are far more than a live "is it aimed right" view needs, and every one of
    // those bytes has to go out over the softAP link. Safe to lower after esp_camera_init() (only
    // *raising* it afterwards overflows the DMA buffer, which was sized for the larger frame_size
    // requested at init). Put back to whatever init settled on (QSXGA, or less if the sensor
    // clamped it) at the end, since runWakeCycle() captures with this same camera init - see
    // maybeRunSetupApWindow(). Going back up to the init size is fine; only exceeding it overflows.
    sensor_t *sensor = esp_camera_sensor_get();
    framesize_t initFramesize = FRAMESIZE_INVALID;
    if (sensor) {
        initFramesize = sensor->status.framesize;
        sensor->set_framesize(sensor, SETUP_AP_STREAM_FRAMESIZE);
    }

    String ssid = String(SETUP_AP_SSID_PREFIX) + getDeviceId();
    // AP+STA (not just AP) so the window can scan for networks - see setupScanCache. The first
    // scan runs in the background right away, before a phone has had time to join.
    WiFi.mode(WIFI_AP_STA);
    WiFi.softAP(ssid.c_str(), SETUP_AP_PASSWORD);
    setupScanCache.clear();
    WiFi.scanNetworks(true, false);
    logf("Setup AP \"%s\" (password \"%s\") up at %s for %lu seconds - connect to check status",
         ssid.c_str(), SETUP_AP_PASSWORD, WiFi.softAPIP().toString().c_str(), SETUP_AP_WINDOW_MS / 1000);

#if SETUP_AP_ENABLE_BLE_ADVERTISING
    // Advertises under the same name as the AP SSID so a companion app can discover which
    // physical unit is which without the installer having to read/type it - the app then joins
    // the AP itself using that name plus the fixed SETUP_AP_PASSWORD above, so nothing secret
    // ever needs to go over BLE. Advertising is stopped for as long as a station is actually
    // connected (below) since it shares the same 2.4GHz radio as the /frame handler and isn't
    // needed once a phone's already joined.
    NimBLEDevice::init(ssid.c_str());
    NimBLEAdvertising *pAdvertising = NimBLEDevice::getAdvertising();
    // NimBLEDevice::init() only sets the GATT device name (visible once connected) - the
    // advertisement payload itself needs the name set separately, or scanners see no name
    // at all. Matches the pattern in NimBLE-Arduino's own NimBLE_Server example.
    pAdvertising->setName(ssid.c_str());
    pAdvertising->start();
    logf("BLE advertising started as \"%s\"", ssid.c_str());
#endif

#if SETUP_AP_ENABLE_BLE_ADVERTISING
    // Was previously the earlier decision - isAdvertising()/softAPgetStationNum() guarded, done
    // right there in the WiFi event handler below - but that handler runs on ESP-IDF's shared
    // "sys_evt" task, which the prebuilt Arduino framework sizes at just 2048 bytes
    // (CONFIG_ESP_SYSTEM_EVENT_TASK_STACK_SIZE - baked into the framework's precompiled libs, not
    // something a plain "framework = arduino" build can resize). NimBLEAdvertising::stop()/start()
    // call several layers deep into the NimBLE host and BT controller HCI code on top of whatever
    // the WiFi driver's own event dispatch has already used - a field crash decoded straight to a
    // "Double exception" (stack corruption, EXCCAUSE=InstructionFetchError, EXCVADDR near NULL) on
    // that exact task, right after this handler had just run, matches a stack overflow far better
    // than the HCI-command-timing theory this comment used to describe. (That theory was plausible
    // too, and this change happens to also fix it as a side effect - see below - but the tiny task
    // stack is the more likely culprit, and isn't something a bit more guarding could ever fix.)
    //
    // Fix: the handler itself now only sets a flag - no NimBLE calls on the sys_evt stack at all.
    // syncAdvertisingToStationCount() below does the actual work, called only from the while()
    // loop further down, which runs on this function's own call stack (the normal Arduino loop
    // task, sized in the tens of KB) - the flag is just an optimisation to skip the check on most
    // iterations, not what the decision is based on (see that function's comment for why).
    //
    // This also happens to close the original race this comment described: stop()/start() calls
    // now only ever originate from one place, one loop iteration apart at minimum, instead of
    // potentially from both the event handler and this function's own teardown in close succession.
    //
    // (2026-09-10: this whole approach still wasn't enough - see SETUP_AP_ENABLE_BLE_ADVERTISING's
    // comment. Left intact, just compiled out, for whenever BLE gets revisited.)
    volatile bool stationCountChanged = false;
    wifi_event_id_t bleAdvertisingEventId = WiFi.onEvent([&stationCountChanged](WiFiEvent_t event, WiFiEventInfo_t info) {
        if (event == ARDUINO_EVENT_WIFI_AP_STACONNECTED || event == ARDUINO_EVENT_WIFI_AP_STADISCONNECTED) {
            stationCountChanged = true;
        }
    });

    // Brings pAdvertising's on/off state in line with whatever WiFi.softAPgetStationNum() actually
    // is right now - idempotent (isAdvertising() guards both branches, same as the old handler),
    // so it's cheap and safe to call on every loop iteration once stationCountChanged is seen,
    // rather than trying to track exactly which event fired. That matters here specifically
    // because acting on the flag is inherently deferred (at least one loop iteration, up to ~10ms,
    // after the event) - by the time this runs, several STACONNECTED/STADISCONNECTED events could
    // have landed in a rapid connect/reconnect (the "observed firing twice in the field" case the
    // old comment above described), and re-deriving from the live station count rather than
    // replaying each event's own remembered intent is what stays correct regardless of how many
    // fired or in what order.
    auto syncAdvertisingToStationCount = [pAdvertising]() {
        if (WiFi.softAPgetStationNum() > 0) {
            if (pAdvertising->isAdvertising()) {
                pAdvertising->stop();
                logLine("Station connected - BLE advertising stopped");
            }
        } else {
            if (!pAdvertising->isAdvertising()) {
                pAdvertising->start();
                logLine("Station disconnected - BLE advertising resumed");
            }
        }
    };
#endif

    uint32_t start = millis();

    WebServer server(80);
    server.on("/", HTTP_GET, [&server, start]() {
        uint32_t elapsedMs = millis() - start;
        uint32_t remainingS = (elapsedMs < SETUP_AP_WINDOW_MS) ? (SETUP_AP_WINDOW_MS - elapsedMs) / 1000 : 0;
        server.send(200, "text/html; charset=utf-8", buildStatusHtml(remainingS));
    });
    // See buildStatusHtml()'s "Set clock from this phone" button. Treated like the GPS clock
    // source: sets the clock (so this boot's remaining telemetry and every later capture get real
    // times), and onClockSyncedThisWake() queues anything captured unsynced this session for
    // re-dating on the next wake - but LAST_SYNC_FILE is left alone, since a phone-set clock says
    // nothing about the uplink or the backlog (see gpsSyncTime()), and the next real sync
    // (NTP/cellular) still corrects whatever small error the phone's own clock had.
    server.on("/settime", HTTP_POST, [&server]() {
        long long epochMs = strtoll(server.arg("epoch_ms").c_str(), nullptr, 10);
        time_t utc = (time_t)(epochMs / 1000);
        // Upper bound 2100-01-01 - just rejects garbage, not a real limit.
        if (utc < CLOCK_PLAUSIBLE_AFTER_EPOCH || utc >= 4102444800LL) {
            logf("Rejected phone clock value \"%s\"", server.arg("epoch_ms").c_str());
            server.send(400, "text/plain", "Rejected - phone time doesn't look valid");
            return;
        }
        setSystemClockUtc(utc, "phone (setup AP)");
        onClockSyncedThisWake();
        server.send(200, "text/plain", "Clock set to " + getISO8601Timestamp() + " UTC");
    });
    // See buildStatusHtml()'s location controls. Stored exactly like a GPS fix (geoLat/geoLon/
    // geoTimeRecorded in CONFIG_FILE), so isNightForExposure() and every telemetry record from
    // here on carry it, and the API sees it the same way. Stamped with the phone's own time,
    // since this boot's clock may not be set yet. 0,0 is rejected - it's this firmware's "no
    // position" value (see DEFAULT_LAT), and toDouble() also returns 0 for unparseable input.
    server.on("/setlocation", HTTP_POST, [&server]() {
        if (!server.hasArg("lat") || !server.hasArg("lon")) {
            server.send(400, "text/plain", "Missing latitude/longitude");
            return;
        }
        double lat = server.arg("lat").toDouble();
        double lon = server.arg("lon").toDouble();
        if (lat < -90 || lat > 90 || lon < -180 || lon > 180 || (lat == 0 && lon == 0)) {
            logf("Rejected phone location \"%s\", \"%s\"", server.arg("lat").c_str(), server.arg("lon").c_str());
            server.send(400, "text/plain", "That doesn't look like a valid latitude, longitude");
            return;
        }

        time_t when = (time_t)(strtoll(server.arg("epoch_ms").c_str(), nullptr, 10) / 1000);
        if (when < CLOCK_PLAUSIBLE_AFTER_EPOCH || when >= 4102444800LL) {
            when = time(nullptr);
        }
        String recorded = "";
        if (when >= CLOCK_PLAUSIBLE_AFTER_EPOCH) {
            struct tm whenTm;
            gmtime_r(&when, &whenTm);
            char buf[25];
            strftime(buf, sizeof(buf), "%Y-%m-%dT%H:%M:%SZ", &whenTm);
            recorded = buf;
        }

        deviceConfig.geoLat = lat;
        deviceConfig.geoLon = lon;
        deviceConfig.geoTimeRecorded = recorded;
        writeDeviceConfig(deviceConfig);

        String accuracy = server.hasArg("accuracy") ? " (phone GPS, +/-" + server.arg("accuracy") + " m)" : " (pasted)";
        logf("Location set from phone (setup AP): %.6f, %.6f%s", lat, lon, accuracy.c_str());
        server.send(200, "text/plain", "Location saved: " + String(lat, 6) + ", " + String(lon, 6));
    });
    // See buildStatusHtml()'s WiFi form and readWifiCredentials(). Not tested against the network
    // here - the radio's busy being the AP - so it's only checked for being well-formed; the next
    // wake's connectWiFiAndSyncTime() is the real test, and its result shows in the log/telemetry.
    // The password itself is never logged.
    // Nearby networks for the setup page's "Find networks" button: a fresh scan merged with
    // everything seen since the window opened (see setupScanCollect()). The scan hops channels for
    // a couple of seconds, which can briefly drop the phone.
    server.on("/scan", HTTP_GET, [&server]() {
        uint32_t waitStart = millis();
        while (WiFi.scanComplete() == WIFI_SCAN_RUNNING && millis() - waitStart < 8000) {
            delay(50);   // the window-open scan is still going
        }
        setupScanCollect(WiFi.scanComplete(), false);
        int n = WiFi.scanNetworks(false, false);
        setupScanCollect(n, true);
        DynamicJsonDocument doc(6144);
        JsonArray nets = doc.to<JsonArray>();
        for (const SetupScanNet &net : setupScanCache) {
            if (nets.size() >= 30) {
                break;
            }
            JsonObject o = nets.createNestedObject();
            o["ssid"] = net.ssid;
            o["rssi"] = net.rssi;
            o["secure"] = net.secure;
            o["now"] = net.seenInLatest;
        }
        logf("Setup AP WiFi scan: %d networks seen now, %u known this window", n < 0 ? 0 : n, (unsigned)setupScanCache.size());
        String body;
        serializeJson(doc, body);
        server.send(200, "application/json", body);
    });
    // See buildStatusHtml()'s "Add to EnviroEyes" section and submitPendingClaim().
    server.on("/claim", HTTP_POST, [&server]() {
        if (server.hasArg("clear")) {
            SD.remove(CLAIM_CODE_FILE);
            logLine("Claim code removed from setup AP");
            server.send(200, "text/plain", "Removed");
            return;
        }
        String code = normaliseClaimCode(server.arg("code"));
        if (code.length() == 0) {
            server.send(400, "text/plain", "That isn't a valid code - it's 8 letters and numbers, like K7QM-4XRB");
            return;
        }
        if (!writeSmallSdFile(CLAIM_CODE_FILE, code)) {
            logLine("Failed to write " CLAIM_CODE_FILE "!");
            server.send(500, "text/plain", "Failed to save to SD card");
            return;
        }
        SD.remove(CLAIM_RESULT_FILE);
        logf("Claim code %s saved from setup AP", maskClaimCode(code).c_str());
        server.send(200, "text/plain", "Saved - " + displayClaimCode(code) + " is sent on the next connection");
    });
    server.on("/wifi", HTTP_POST, [&server]() {
        if (server.hasArg("reset")) {
            SD.remove(WIFI_CREDENTIALS_FILE);
            markNetworkConfigChangedOnBoard();
            logLine("WiFi override cleared from setup AP - back to built-in network");
            server.send(200, "text/plain", String("Cleared - will use built-in network \"") + WIFI_SSID + "\" from the next wake");
            return;
        }

        String ssid = server.arg("ssid");
        String password = server.arg("password");
        ssid.trim();
        // 802.11 SSID max 32 bytes; WPA2 passphrase 8-63 chars, or 64 hex digits for a raw PSK.
        if (ssid.length() == 0 || ssid.length() > 32) {
            server.send(400, "text/plain", "Network name must be 1-32 characters");
            return;
        }
        if (password.length() > 0 && (password.length() < 8 || password.length() > 64)) {
            server.send(400, "text/plain", "Password must be 8-64 characters (or blank for an open network)");
            return;
        }

        DynamicJsonDocument doc(256);
        doc["ssid"] = ssid;
        doc["password"] = password;
        File file = SD.open(WIFI_CREDENTIALS_FILE, "w");
        if (!file) {
            logLine("Failed to write " WIFI_CREDENTIALS_FILE "!");
            server.send(500, "text/plain", "Failed to save to SD card");
            return;
        }
        serializeJson(doc, file);
        file.close();
        markNetworkConfigChangedOnBoard();
        logf("WiFi network set from setup AP: \"%s\" (%s)", ssid.c_str(), password.length() ? "with password" : "open");
        server.send(200, "text/plain", "Saved - will join \"" + ssid + "\" from the next wake");
    });
    // See buildStatusHtml()'s uplink checkboxes. Takes effect from this same boot's sync, since
    // the setup window runs before it (see maybeRunSetupApWindow()).
    // See buildStatusHtml()'s Settings form. Validated as a whole and only saved if every field is
    // OK. Takes effect from this same boot (the window runs before its sync - e.g. a shorter
    // autoSyncPeriodS can make this boot sync), until the API's Device row overwrites it.
    server.on("/settings", HTTP_POST, [&server]() {
        long cameraIntervalS = server.arg("cameraIntervalS").toInt();
        long autoSyncPeriodS = server.arg("autoSyncPeriodS").toInt();
        String apiUrl = server.arg("apiUrl");
        apiUrl.trim();
        if (cameraIntervalS < 10 || cameraIntervalS > 86400) {
            server.send(400, "text/plain", "Camera interval must be 10-86400 seconds");
            return;
        }
        if (autoSyncPeriodS < 60 || autoSyncPeriodS > 604800) {
            server.send(400, "text/plain", "Auto sync period must be 60-604800 seconds (1 minute to 7 days)");
            return;
        }
        long configCheckIntervalS = server.arg("configCheckIntervalS").toInt();
        if (configCheckIntervalS != 0 && (configCheckIntervalS < 30 || configCheckIntervalS > 86400)) {
            server.send(400, "text/plain", "Config check interval must be 0 (off) or 30-86400 seconds");
            return;
        }
        if (!(apiUrl.startsWith("https://") || apiUrl.startsWith("http://")) || apiUrl.length() > 200
            || parseApiUrl(apiUrl).host.length() == 0) {
            server.send(400, "text/plain", "API URL must start with https:// (or http://) and include a host");
            return;
        }
        String irMode = server.arg("irMode");   // only sent when there's an IR board
        if (server.hasArg("irMode") && irMode != "auto" && irMode != "off" && irMode != "night") {
            server.send(400, "text/plain", "Unknown infrared setting");
            return;
        }
        deviceConfig.cameraIntervalS = (uint32_t)cameraIntervalS;
        deviceConfig.autoSyncPeriodS = (uint32_t)autoSyncPeriodS;
        deviceConfig.configCheckIntervalS = (uint32_t)configCheckIntervalS;
        deviceConfig.supportMode = server.arg("supportMode") == "1";
        deviceConfig.apiUrl = apiUrl;
        if (server.hasArg("irMode")) {
            deviceConfig.irMode = irMode;
            deviceConfig.irColour = server.arg("irColour") == "1";
        }
        writeDeviceConfig(deviceConfig);
        logf("Settings set from setup AP: cameraIntervalS=%u autoSyncPeriodS=%u configCheckIntervalS=%u supportMode=%d apiUrl=%s irMode=%s",
             (unsigned)deviceConfig.cameraIntervalS, (unsigned)deviceConfig.autoSyncPeriodS, (unsigned)deviceConfig.configCheckIntervalS,
             (int)deviceConfig.supportMode, deviceConfig.apiUrl.c_str(), deviceConfig.irMode.c_str());
        server.send(200, "text/plain", "Saved - the server's values will replace these at the next successful sync");
    });
    // See buildStatusHtml()'s infrared section, which is only there when an IR board is.
    server.on("/irtest", HTTP_POST, [&server]() {
        if (!irDriver.present()) {
            server.send(409, "text/plain", "No IR board found");
        } else if (server.arg("on") == "1") {
            server.send(200, "text/plain", startIrTest());
        } else {
            stopIrTest();
            server.send(200, "text/plain", "LEDs off");
        }
    });
    server.on("/irswap", HTTP_POST, [&server]() {
        if (!irDriver.present()) {
            server.send(409, "text/plain", "No IR board found");
            return;
        }
        if (deviceConfig.irFilterDirection != "auto") {
            server.send(409, "text/plain", "Not changed - the direction is fixed as \"" + deviceConfig.irFilterDirection +
                        "\" on the website. Set it to Auto there first.");
            return;
        }
        bool saved = setIrFilterReversed(!irDriver.reversed());
        logf("IR filter direction swapped from setup AP: now %s%s", irDriver.reversed() ? "reversed" : "normal", saved ? "" : " - NOT SAVED");
        if (irTestOn) {
            startIrTest();   // moving the filter switches the LEDs off
        } else {
            ensureIrFilter(IrFilter::Day);
        }
        server.send(200, "text/plain", String("Swapped - filter wiring is now \"") + (irDriver.reversed() ? "reversed" : "normal") +
                    (saved ? "\"" : "\", but it could not be saved"));
    });
    server.on("/uplinks", HTTP_POST, [&server]() {
        if (!server.hasArg("wifi") || !server.hasArg("cellular")) {
            server.send(400, "text/plain", "Missing wifi/cellular");
            return;
        }
        deviceConfig.wifiEnabled = server.arg("wifi") == "1";
        deviceConfig.cellularEnabled = server.arg("cellular") == "1";
        writeDeviceConfig(deviceConfig);
        markNetworkConfigChangedOnBoard();
        logf("Uplinks set from setup AP: WiFi %s, cellular %s", deviceConfig.wifiEnabled ? "on" : "off",
             deviceConfig.cellularEnabled ? "on" : "off");
        bool anyOn = deviceConfig.wifiEnabled || (deviceConfig.cellularEnabled && CELLULAR_UPLINK_ENABLED);
        server.send(200, "text/plain", String("Saved - WiFi ") + (deviceConfig.wifiEnabled ? "on" : "off") +
                    ", cellular " + (deviceConfig.cellularEnabled ? "on" : "off") +
                    (anyOn ? "" : ". WARNING: no uplink - this camera will not connect."));
    });
    // See buildStatusHtml()'s "Finished" button: ends this window now and cancels the rest of
    // this power cycle's windows (see armSetupApWindows()). This boot carries on to its sync.
    bool closeRequested = false;
    server.on("/close", HTTP_POST, [&server, &closeRequested]() {
        closeRequested = true;
        setupApWindowsLeft = 0;
        logLine("Setup AP closed from its page - no more setup windows until the next power cycle");
        server.send(200, "text/plain", "Closed. The hotspot turns off in a moment, and the camera carries on normally.");
    });
    server.on("/frame", HTTP_GET, [&server]() {
        // One JPEG straight off the camera per request, never touching SD - see buildStatusHtml()'s
        // live view for why this isn't a continuous stream any more.
        camera_fb_t *frame = esp_camera_fb_get();
        if (!frame) {
            server.send(503, "text/plain", "No frame");
            return;
        }
        server.sendHeader("Cache-Control", "no-store");
        server.setContentLength(frame->len);
        server.send(200, "image/jpeg", "");
        server.client().write(frame->buf, frame->len);
        esp_camera_fb_return(frame);
    });
    server.begin();

    while (millis() - start < SETUP_AP_WINDOW_MS) {
        server.handleClient();
        if (irTestOn && millis() - irTestStartedMs >= IR_TEST_MAX_MS) {
            stopIrTest();
        }
        if (closeRequested) {
            delay(500);   // let the reply reach the phone before the AP goes
            break;
        }
        if (WiFi.scanComplete() >= 0) {
            int found = WiFi.scanComplete();
            setupScanCollect(found, false);
            logf("Setup AP: %d networks seen as the window opened", found);
        }
#if SETUP_AP_ENABLE_BLE_ADVERTISING
        if (stationCountChanged) {
            stationCountChanged = false;
            syncAdvertisingToStationCount();
        }
#endif
        delay(10);
    }

    // (No telemetry record here any more - the shutdown record written right before deep sleep
    // (see loop()) has an uptimeSeconds that already covers this window.)

    server.close();
    stopIrTest();
#if SETUP_AP_ENABLE_BLE_ADVERTISING
    // Unregistered before touching BLE/WiFi teardown mainly so softAPdisconnect() below (which
    // forcibly drops any connected station, firing one last STADISCONNECTED) doesn't set
    // stationCountChanged on a variable that's about to go out of scope - the handler itself no
    // longer touches pAdvertising directly (see its comment above), so this is a smaller concern
    // than it used to be, but there's no reason to leave it registered any longer than needed either.
    WiFi.removeEvent(bleAdvertisingEventId);
    // Called here too (guarded, same as syncAdvertisingToStationCount()) in case a final
    // stationCountChanged landed in the last few milliseconds before the loop's own deadline
    // check and never got processed - isAdvertising() makes this a no-op if the loop already
    // stopped it (or it was never advertising, e.g. a station was connected right up to the
    // window closing).
    if (pAdvertising->isAdvertising()) {
        pAdvertising->stop();
    }

    // Deliberately NOT calling NimBLEDevice::deinit() here. It signals NimBLE's separate host
    // FreeRTOS task to unwind out of nimble_port_run() and returns immediately, without waiting
    // for that task to actually finish self-deleting - and then goes on to tear down the BT
    // controller out from under it. Confirmed in the field (firmware.elf backtraces decoded
    // straight into NimBLEDevice::host_task()) as a reliably reproducible "Guru Meditation
    // Error ... InstrFetchProhibited" panic, PC=0. This is a known, unresolved bug in
    // NimBLE-Arduino itself (https://github.com/h2zero/NimBLE-Arduino/issues/803) - a 50ms delay
    // patched into deinit() (see lib/NimBLE-Arduino/src/NimBLEDevice.cpp, the same workaround
    // reported upstream) did not stop it recurring on every single AP window in the field, so
    // this isn't just a timing window worth widening further.
    //
    // We don't need a graceful BLE shutdown here: this boot is headed straight for
    // esp_deep_sleep_start() (or, in support mode, further wake cycles that never call
    // NimBLEDevice::init() again - see setup()/loop()), and deep sleep power-collapses the radio
    // hardware regardless of what state NimBLE's host stack thinks it's in. pAdvertising->stop()
    // above already silences the actual over-the-air advertising; leaving the host task/BT
    // controller nominally "initialized" but idle until the chip sleeps is a smaller risk than a
    // guaranteed crash on every setup/support-mode boot.
#endif
    // Deliberately NOT calling WiFi.softAPdisconnect()/WiFi.mode(WIFI_OFF) here (whether or not
    // SETUP_AP_ENABLE_BLE_ADVERTISING is on) - found 2026-09-10 when a field panic decoded to the
    // exact same signature as the NimBLEDevice::deinit() one above (Double exception,
    // task="sys_evt", PC in FreeRTOS's _xt_context_save - i.e. that 2KB stack overflowing again)
    // landed right around here, even though this handler no longer touches NimBLE at all (see
    // above) and NimBLEDevice::deinit() is never called. Every normal (non-setup-AP) wake cycle
    // calls WiFi.mode(WIFI_OFF) too (see
    // loop(), a few lines after this function returns) with no such crash ever seen there - the one
    // thing different here is that NimBLE's BT controller is still live at this exact moment (by
    // the design above), so WiFi/BT coexistence event handling on top of an already-tight sys_evt
    // stack is the leading theory. loop() calls WiFi.disconnect(true); WiFi.mode(WIFI_OFF); itself,
    // unconditionally, moments after this function returns either way - so doing it again here was
    // always redundant, and cutting it is a free way to shrink exposure to this even if it doesn't
    // fully explain it. If a "Double exception"/sys_evt panic recurs even after this, the BT
    // controller staying live through to loop()'s own WiFi.mode(WIFI_OFF) call is the next thing to
    // chase - not something to fix here without hardware to confirm it against.
    if (sensor && initFramesize != FRAMESIZE_INVALID) {
        sensor->set_framesize(sensor, initFramesize);
        // Flush whatever the frame buffers still hold from preview-size capture, so the next real
        // capture (and its warmup, which deviceConfig.cameraWarmupFrames can set to 0) starts clean.
        for (int i = 0; i < 2; i++) {
            camera_fb_t *stale = esp_camera_fb_get();
            if (stale) {
                esp_camera_fb_return(stale);
            }
        }
    }

    logLine("Setup AP window closed");
}

void loop()
{
    // Nothing should be on by now, but the IR board would hold it right through deep sleep.
    if (irDriver.present() && !irDriver.allOff()) {
        logLine("IR board didn't respond when switching everything off!");
    }

    logLine("Disable camera");
    esp_camera_deinit();

    logLine("Power off camera");
    setCameraPower(false);

    WiFi.disconnect(true);
    WiFi.mode(WIFI_OFF);

    // Defensive - runWakeCycle() already powers the modem down at its end, but an early return in
    // there (or a future code path) could skip that, and the modem drains the battery if left on
    // through deep sleep. No-op when it's already off.
    modemPowerOff();

    // A new firmware image was installed this wake - restart into it (its trial boot) instead of
    // sleeping. And a trial image that never reached the API goes back to the previous firmware.
    if (g_otaRebootPending) {
        logLine("Restarting into the new firmware");
        delay(200);
        esp_restart();
    }
    otaRollBackUnconfirmedTrial();

    // Support mode (set remotely via the API - see DeviceConfig::supportMode) keeps the board
    // awake instead of deep-sleeping, repeating the normal capture/telemetry/upload cycle on
    // cameraIntervalS instead of going quiet - so it stays reliably reachable, and imagery/
    // telemetry keep flowing, while someone's working on it. Each cycle re-reads config.json
    // (see runWakeCycle() -> readDeviceConfig()) and re-applies whatever the API's Device row
    // says (see applyDeviceConfigFromApiResponse()), which is how support mode being turned back
    // off ever gets noticed - falls through to the normal deep-sleep path below the next time
    // loop() runs after that.
    //
    // Ignored below BATTERY_LOW_PERCENT_15 - staying awake and uploading every cycle is exactly
    // what a battery that low can least afford, so this falls through to the normal (floored)
    // deep-sleep path instead, same as if support mode were off.
    uint8_t batteryPercent = get_battery_percent(get_battery_voltage());
    if (deviceConfig.supportMode && batteryPercent >= BATTERY_LOW_PERCENT_15) {
        // Waits only what's left until nextCaptureDueMs (set by capturePhoto() off the capture
        // this cycle already took, further up the stack in runWakeCycle()) rather than a flat
        // cameraIntervalS - the telemetry/image uploads and any GPS fix in between eat into that
        // budget, so a fixed delay on top would drift the actual interval between captures later
        // by however long each cycle's own work took. Rollover-safe subtraction, same as
        // captureIfDueDuringUpload().
        int32_t remainingMs = (int32_t)(nextCaptureDueMs - millis());
        if (remainingMs > 0) {
            logf("Support mode active - waiting %ld ms to keep captures ~%u s apart", (long)remainingMs, deviceConfig.cameraIntervalS);
            delay((uint32_t)remainingMs);
        } else {
            logLine("Support mode active - already past due for the next capture, continuing immediately");
        }
        runWakeCycle();
        return;
    } else if (deviceConfig.supportMode) {
        logf("Support mode active but battery at %u%% - ignoring support mode and deep-sleeping instead", batteryPercent);
    }

    // Still inside the setup window's boot budget (see SETUP_AP_MAX_BOOT_COUNT) - runSetupApWindow()
    // just ran for minutes on its own, so skip the normal wait on top of that and make the next
    // boot (and its own setup window, while the budget lasts) available almost immediately instead.
    // Likewise with a remote setup-AP request waiting (see setupApRequestPending): the installer
    // is standing there, so open it straight away rather than after a full interval.
    uint32_t sleepSeconds = (setupApWindowsLeft > 0 || setupApRequestPending != 0)
                                ? SETUP_AP_NEXT_BOOT_DELAY_S : computeSleepSeconds(deviceConfig);
    // Shutdown record - the last thing before deep sleep, after the camera, WiFi and modem are all
    // off, so voltage_mv is the resting battery and uptimeSeconds is this whole wake's awake time
    // (setup window, sync, capture, uploads, teardown). With sleepSeconds alongside, each wake's
    // duty cycle and charge used can be worked out on the server. Uploaded on the next sync, like
    // any other pending record.
    {
        TelemetryCounts counts = readCounts();
        counts.pendingTelemetry++;
        writeTelemetryFile(getDatedPath(),
                           buildTelemetryJson(getTelemetryTimestamp(), getDeviceId(), get_battery_voltage(), get_solar_voltage(),
                                              (uint32_t)(millis() / 1000), deviceConfig.geoLat, deviceConfig.geoLon,
                                              deviceConfig.geoTimeRecorded, counts, (int32_t)sleepSeconds));
        writeCounts(counts);
    }
    logf("Enter esp32 goto deepsleep for %u seconds!", sleepSeconds);
    esp_sleep_enable_timer_wakeup((uint64_t)sleepSeconds * uS_TO_S_FACTOR);
    delay(200);
    esp_deep_sleep_start();
}
