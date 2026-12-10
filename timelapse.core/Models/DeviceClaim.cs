using System.ComponentModel.DataAnnotations;
using System.Text.Json.Serialization;

namespace timelapse.core.models;

// A one-time code for adding a camera to a team (and optionally straight onto a viewpoint)
// without Venari staff registering it first. A team admin makes one on the website, the
// installer types it into the camera's setup page, and the camera sends it to the API on its
// next connection (POST api/DeviceClaims/Redeem, with its device secret). That creates the Device
// row if the serial number is new, gives the camera to the team and opens its assignment.
//
// The code is short enough to type (8 characters, see DeviceClaimCode), so it's only good once
// and expires (ExpiresAt), and wrong guesses are rate-limited per serial number.
public class DeviceClaim
{
    public int Id {get; set;}
    // Normalised form (DeviceClaimCode.Normalise) - unique.
    [Required]
    public string Code {get; set;} = "";
    public int TeamId {get; set;}
    [JsonIgnore]
    public Team Team {get; set;} = null!;
    // Null = add the camera to the team only (it starts in maintenance).
    public int? ViewpointId {get; set;}
    [JsonIgnore]
    public Viewpoint? Viewpoint {get; set;}
    // AspNetUsers.Id - FK configured in AppDbContext.
    public string? CreatedByUserId {get; set;}
    // Made by Venari staff: may take a camera that already belongs to another team (moving it to
    // this one). A team admin's code can only add a new camera or one the team already owns.
    public bool CreatedByStaff {get; set;}
    public DateTime CreatedAt {get; set;} = DateTime.UtcNow;
    public DateTime ExpiresAt {get; set;}
    public DateTime? CancelledAt {get; set;}

    // Set once a camera has used it.
    public DateTime? UsedAt {get; set;}
    public int? DeviceId {get; set;}
    [JsonIgnore]
    public Device? Device {get; set;}

    // The last time a camera tried this code and was turned away (e.g. it belongs to another
    // team) - shown on the website so whoever made the code can see why nothing happened.
    public string? LastError {get; set;}
    public DateTime? LastErrorAt {get; set;}
    public string? LastErrorSerialNumber {get; set;}

    public bool IsUsable(DateTime now) => UsedAt == null && CancelledAt == null && ExpiresAt > now;
}

// The code itself: 8 characters from Crockford's base32 alphabet (no I, L, O or U), shown as
// XXXX-XXXX. 40 bits - plenty for a code that's only good once, for a day, with guesses
// rate-limited. Typing is forgiving: case, spaces and dashes are ignored, and I/L read as 1, O as 0.
public static class DeviceClaimCode
{
    public const string Alphabet = "0123456789ABCDEFGHJKMNPQRSTVWXYZ";
    public const int Length = 8;

    public static string Generate()
    {
        var bytes = System.Security.Cryptography.RandomNumberGenerator.GetBytes(Length);
        var chars = new char[Length];
        for (int i = 0; i < Length; i++)
        {
            chars[i] = Alphabet[bytes[i] & 31];   // 256 is a multiple of 32, so no bias
        }
        return new string(chars);
    }

    // Uppercase, separators dropped, look-alikes mapped. Null if what's left isn't a valid code.
    public static string? Normalise(string? input)
    {
        if (string.IsNullOrWhiteSpace(input)) return null;
        var sb = new System.Text.StringBuilder(Length);
        foreach (var raw in input.ToUpperInvariant())
        {
            if (raw == '-' || raw == ' ' || raw == '_') continue;
            char c = raw switch { 'I' or 'L' => '1', 'O' => '0', _ => raw };
            if (Alphabet.IndexOf(c) < 0) return null;
            sb.Append(c);
        }
        return sb.Length == Length ? sb.ToString() : null;
    }

    public static string Display(string code) =>
        code.Length == Length ? code[..4] + "-" + code[4..] : code;
}
