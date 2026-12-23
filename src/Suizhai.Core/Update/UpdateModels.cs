using System.Globalization;

namespace Suizhai.Core.Update;

/// <summary>轻量语义版本号（支持 v2.3.0、2.3.0-beta.1、忽略 +build 元数据）。</summary>
public readonly struct AppVersion : IComparable<AppVersion>, IEquatable<AppVersion>
{
    public int Major { get; }
    public int Minor { get; }
    public int Patch { get; }
    public string Prerelease { get; }

    public bool IsPrerelease => Prerelease.Length > 0;

    public AppVersion(int major, int minor, int patch, string prerelease = "")
    {
        Major = major;
        Minor = minor;
        Patch = patch;
        Prerelease = prerelease ?? "";
    }

    public static bool TryParse(string? raw, out AppVersion version)
    {
        version = default;
        if (string.IsNullOrWhiteSpace(raw)) return false;
        var s = raw.Trim();
        if (s.StartsWith('v') || s.StartsWith('V')) s = s[1..];
        var plus = s.IndexOf('+');
        if (plus >= 0) s = s[..plus];

        var prerelease = "";
        var dash = s.IndexOf('-');
        if (dash >= 0)
        {
            prerelease = s[(dash + 1)..];
            s = s[..dash];
            if (!IsValidPrerelease(prerelease)) return false;
        }

        var parts = s.Split('.');
        if (parts.Length is < 2 or > 4) return false;
        if (!TryParseNonNegativeInt(parts[0], out var major)) return false;
        if (!TryParseNonNegativeInt(parts[1], out var minor)) return false;
        var patch = 0;
        if (parts.Length >= 3 && !TryParseNonNegativeInt(parts[2], out patch)) return false;
        if (parts.Length == 4 && !TryParseNonNegativeInt(parts[3], out _)) return false;

        version = new AppVersion(major, minor, patch, prerelease);
        return true;
    }

    static bool TryParseNonNegativeInt(string part, out int value) =>
        int.TryParse(part, NumberStyles.None, CultureInfo.InvariantCulture, out value) && value >= 0;

    static bool IsValidPrerelease(string prerelease)
    {
        if (prerelease.Length == 0) return false;
        foreach (var seg in prerelease.Split('.'))
        {
            if (seg.Length == 0) return false;
            foreach (var c in seg)
            {
                var valid = c is (>= '0' and <= '9') or (>= 'A' and <= 'Z') or (>= 'a' and <= 'z') or '-';
                if (!valid) return false;
            }
        }
        return true;
    }

    public int CompareTo(AppVersion other)
    {
        var c = Major.CompareTo(other.Major);
        if (c != 0) return c;
        c = Minor.CompareTo(other.Minor);
        if (c != 0) return c;
        c = Patch.CompareTo(other.Patch);
        if (c != 0) return c;

        // 正式版高于同版本号的预发布版（2.3.0 > 2.3.0-beta.1）
        if (Prerelease.Length == 0 && other.Prerelease.Length == 0) return 0;
        if (Prerelease.Length == 0) return 1;
        if (other.Prerelease.Length == 0) return -1;

        var left = Prerelease.Split('.');
        var right = other.Prerelease.Split('.');
        var len = Math.Min(left.Length, right.Length);
        for (var i = 0; i < len; i++)
        {
            var lNum = TryParseNonNegativeInt(left[i], out var li);
            var rNum = TryParseNonNegativeInt(right[i], out var ri);
            if (lNum && rNum) c = li.CompareTo(ri);
            else if (lNum != rNum) c = lNum ? -1 : 1;
            else c = string.Compare(left[i], right[i], StringComparison.OrdinalIgnoreCase);
            if (c != 0) return c;
        }
        return left.Length.CompareTo(right.Length);
    }

    public bool Equals(AppVersion other) => CompareTo(other) == 0;
    public override bool Equals(object? obj) => obj is AppVersion other && Equals(other);

    public override int GetHashCode()
    {
        var hash = new HashCode();
        hash.Add(Major);
        hash.Add(Minor);
        hash.Add(Patch);
        if (Prerelease.Length > 0)
        {
            foreach (var seg in Prerelease.Split('.'))
            {
                if (TryParseNonNegativeInt(seg, out var num)) hash.Add(num);
                else hash.Add(seg, StringComparer.OrdinalIgnoreCase);
            }
        }
        return hash.ToHashCode();
    }

    public override string ToString() => IsPrerelease ? $"{Major}.{Minor}.{Patch}-{Prerelease}" : $"{Major}.{Minor}.{Patch}";

    public static bool operator >(AppVersion a, AppVersion b) => a.CompareTo(b) > 0;
    public static bool operator <(AppVersion a, AppVersion b) => a.CompareTo(b) < 0;
    public static bool operator >=(AppVersion a, AppVersion b) => a.CompareTo(b) >= 0;
    public static bool operator <=(AppVersion a, AppVersion b) => a.CompareTo(b) <= 0;
    public static bool operator ==(AppVersion a, AppVersion b) => a.Equals(b);
    public static bool operator !=(AppVersion a, AppVersion b) => !a.Equals(b);
}

public sealed record ReleaseInfo(
    AppVersion Version,
    string TagName,
    string ReleaseNotes,
    Uri HtmlUrl,
    Uri ZipUrl,
    string ZipFileName,
    long ZipSize,
    Uri ChecksumsUrl,
    DateTimeOffset? PublishedAt);

public sealed record UpdateCheckResult(AppVersion CurrentVersion, ReleaseInfo? Latest, bool HasUpdate);

public sealed record UpdateProgress(string Stage, long BytesReceived, long? TotalBytes)
{
    public double? Fraction => TotalBytes is > 0 ? Math.Clamp((double)BytesReceived / TotalBytes.Value, 0, 1) : null;
}

public sealed record StagedUpdate(string StageDirectory, string ExecutablePath, IReadOnlyList<string> AuxiliaryFiles);
