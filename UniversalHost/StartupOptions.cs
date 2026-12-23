using System;

namespace UniversalHost;

internal sealed record StartupOptions(string? ProjectPath, string? Error)
{
    public static StartupOptions Parse(string[]? args)
    {
        if (args is not { Length: > 0 })
            return new(null, null);

        string? projectPath = null;
        for (var i = 0; i < args.Length; i++)
        {
            string? candidate;
            switch (args[i])
            {
                case "--open":
                    if (++i == args.Length)
                        return new(null, Strings.ProvideAProjectPathAfterOpen);
                    candidate = args[i];
                    break;
                default:
                    if (args[i].StartsWith("-", StringComparison.Ordinal))
                        return new(null, Strings.UnknownArgument(args[i]));
                    candidate = args[i];
                    break;
            }

            if (projectPath != null)
                return new(null, Strings.OpenOneProjectAtATime);
            projectPath = candidate;
        }

        return new(projectPath, null);
    }
}
