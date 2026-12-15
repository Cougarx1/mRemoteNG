using System;
using System.Collections.Generic;
using System.Text;

namespace mRemoteNG.Tools;

// Windows argv template parsing for IntegratedProgram only. Parse the configured
// syntax before substitution so connection data cannot create operand boundaries.
internal static class IntegratedArgumentTemplate
{
    internal readonly record struct Operand(string Text, bool PreserveEmpty);

    internal static IEnumerable<Operand> Parse(string template)
    {
        if (template.IndexOf('\0') >= 0)
            throw new ArgumentException("Integrated argument template cannot contain a null character.", nameof(template));

        int index = 0;
        while (index < template.Length)
        {
            while (index < template.Length && IsSeparator(template[index])) index++;
            if (index == template.Length) yield break;

            var text = new StringBuilder();
            bool quoted = false;
            bool preserveEmpty = false;
            while (index < template.Length)
            {
                int backslashes = 0;
                while (index < template.Length && template[index] == '\\')
                {
                    backslashes++;
                    index++;
                }

                if (index < template.Length && template[index] == '"')
                {
                    text.Append('\\', backslashes / 2);
                    if (backslashes % 2 != 0)
                    {
                        text.Append('"');
                        index++;
                    }
                    else
                    {
                        preserveEmpty = true;
                        if (quoted && index + 1 < template.Length && template[index + 1] == '"')
                        {
                            text.Append('"');
                            index += 2;
                        }
                        else
                        {
                            quoted = !quoted;
                            index++;
                        }
                    }
                }
                else
                {
                    text.Append('\\', backslashes);
                    if (index == template.Length || (!quoted && IsSeparator(template[index]))) break;
                    text.Append(template[index++]);
                }
            }

            yield return new Operand(text.ToString(), preserveEmpty);
        }
    }

    private static bool IsSeparator(char value) => value is ' ' or '\t';
}
