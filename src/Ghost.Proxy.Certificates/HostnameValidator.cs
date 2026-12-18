namespace Ghost.Proxy.Certificates;

internal static class HostnameValidator
{
    public static bool IsValid(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
            return false;

        var hostname = Normalize(value);
        if (hostname.Length is 0 or > 253)
            return false;

        foreach (var label in hostname.Split('.'))
        {
            if (label.Length is 0 or > 63)
                return false;

            if (label[0] == '-' || label[^1] == '-')
                return false;

            foreach (var character in label)
            {
                if (!char.IsAsciiLetterOrDigit(character) && character != '-')
                    return false;
            }
        }

        return true;
    }

    public static string Normalize(string value) =>
        value.Trim().TrimEnd('.').ToLowerInvariant();
}