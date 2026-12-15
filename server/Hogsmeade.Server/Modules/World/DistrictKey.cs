using System.Globalization;

namespace Hogsmeade.Server.Modules.World;

public readonly record struct DistrictKey(int X, int Y)
{
    public const string DefaultDistrictId = "d_0_0";

    public static DistrictKey Default => new(0, 0);

    public string Id => ToId();

    public static DistrictKey Parse(string? districtId)
    {
        if (string.IsNullOrWhiteSpace(districtId) || districtId == "default")
        {
            return Default;
        }

        var span = districtId.AsSpan();
        if (span[0] == 'd' && span[1] == '_')
        {
            span = span[2..];
        }

        var separator = span.IndexOf('_');
        if (separator <= 0 || separator == span.Length - 1)
        {
            throw new FormatException($"Invalid district id '{districtId}'. Expected 'd_<x>_<y>'.");
        }

        var x = int.Parse(span[..separator], NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture);
        var y = int.Parse(span[(separator + 1)..], NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture);
        return new DistrictKey(x, y);
    }

    public string ToId() => string.Create(CultureInfo.InvariantCulture, $"d_{X}_{Y}");

    public override string ToString() => ToId();
}
