using System.Text;

namespace Toren.DotNet.Execution.Services;

/// <summary>
/// Splits a command-line string (such as launchSettings.json "commandLineArgs") into arguments,
/// using the Windows/.NET rules: whitespace separates arguments, double quotes group them,
/// and backslashes are literal except directly before a double quote.
/// </summary>
public static class CommandLineArguments
{
    public static IReadOnlyList<string> Split(string? commandLine)
    {
        var arguments = new List<string>();
        if (string.IsNullOrWhiteSpace(commandLine))
        {
            return arguments;
        }

        var current = new StringBuilder();
        var inQuotes = false;
        var hasArgument = false;
        for (var index = 0; index < commandLine.Length; index++)
        {
            var character = commandLine[index];
            if (character == '\\')
            {
                var backslashes = 0;
                while (index < commandLine.Length && commandLine[index] == '\\')
                {
                    backslashes++;
                    index++;
                }

                if (index < commandLine.Length && commandLine[index] == '"')
                {
                    // 2n backslashes + quote: n backslashes, quote toggles quoting.
                    // 2n+1 backslashes + quote: n backslashes and a literal quote.
                    current.Append('\\', backslashes / 2);
                    if (backslashes % 2 == 0)
                    {
                        inQuotes = !inQuotes;
                    }
                    else
                    {
                        current.Append('"');
                    }
                }
                else
                {
                    current.Append('\\', backslashes);
                    index--;
                }

                hasArgument = true;
                continue;
            }

            if (character == '"')
            {
                inQuotes = !inQuotes;
                hasArgument = true;
                continue;
            }

            if (char.IsWhiteSpace(character) && !inQuotes)
            {
                if (hasArgument)
                {
                    arguments.Add(current.ToString());
                    current.Clear();
                    hasArgument = false;
                }

                continue;
            }

            current.Append(character);
            hasArgument = true;
        }

        if (hasArgument)
        {
            arguments.Add(current.ToString());
        }

        return arguments;
    }
}
