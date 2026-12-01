namespace GoatDM;

internal static class BrowserHandoff
{
    public static string? GetUrlArgument(IReadOnlyList<string> arguments)
    {
        for (var index = 0; index + 1 < arguments.Count; index++)
        {
            if (!arguments[index].Equals("--url", StringComparison.OrdinalIgnoreCase))
                continue;

            var value = arguments[index + 1];
            if (!Uri.TryCreate(value, UriKind.Absolute, out var handoff)
                || !handoff.Scheme.Equals("goatdm", StringComparison.OrdinalIgnoreCase)
                || !handoff.Host.Equals("add", StringComparison.OrdinalIgnoreCase))
                return null;

            var query = System.Web.HttpUtility.ParseQueryString(handoff.Query);
            var url = query.Get("url");
            if (!Uri.TryCreate(url, UriKind.Absolute, out var target)
                || !(target.Scheme.Equals("http", StringComparison.OrdinalIgnoreCase)
                    || target.Scheme.Equals("https", StringComparison.OrdinalIgnoreCase))
                || string.IsNullOrWhiteSpace(target.Host))
                return null;
            return target.AbsoluteUri;
        }

        return null;
    }
}
