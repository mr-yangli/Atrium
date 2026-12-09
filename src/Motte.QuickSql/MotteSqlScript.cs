using System.Text;

namespace Motte.QuickSql;

/// <summary>
/// Splits a SQL script into the statements a driver should be handed one at a time.
/// </summary>
/// <remarks>
/// <para>
/// A batch sent as a single command is not portable: some servers run only its first statement, which would
/// leave a migration recorded as applied while half of its work never ran (observed on Xugu for
/// <c>INSERT …; INSERT …</c>). PostgreSQL tolerates batches, MySQL's driver does, and neither is the case the
/// framework can rely on, so the runner sends statement by statement.
/// </para>
/// <para>
/// The scanner tracks quoted text and both comment forms, which is what a migration script needs. It does not
/// understand dollar-quoted bodies or <c>BEGIN … END</c> blocks: a script whose semicolons are structural
/// rather than separating must be a single statement, or belongs in a seed contributor instead.
/// </para>
/// </remarks>
public static class MotteSqlScript
{
    /// <summary>
    /// The non-empty statements in <paramref name="sql"/>, in source order and without their separators.
    /// </summary>
    /// <param name="sql">The script text.</param>
    public static IReadOnlyList<string> SplitStatements(string sql)
    {
        ArgumentNullException.ThrowIfNull(sql);
        List<string> statements = [];
        var builder = new StringBuilder();
        var quote = default(char?);

        for (var index = 0; index < sql.Length; index++)
        {
            var current = sql[index];
            var next = index + 1 < sql.Length ? sql[index + 1] : '\0';

            if (quote is { } open)
            {
                builder.Append(current);
                if (current == open)
                {
                    quote = null;
                }

                continue;
            }

            if (current == '\'' || current == '"' || current == '`')
            {
                quote = current;
                builder.Append(current);
                continue;
            }

            // A line comment runs to the end of the line, and a semicolon inside it is text.
            if (current == '-' && next == '-')
            {
                while (index < sql.Length && sql[index] != '\n')
                {
                    index++;
                }

                builder.Append('\n');
                continue;
            }

            if (current == '/' && next == '*')
            {
                index += 2;
                while (index + 1 < sql.Length && !(sql[index] == '*' && sql[index + 1] == '/'))
                {
                    index++;
                }

                index++;

                // Replaced by a space, not by nothing: the comment sits between tokens, and dropping it
                // entirely welds them together — "SELECT/* c */1" would leave the server parsing SELECT1.
                if (builder.Length == 0 || !char.IsWhiteSpace(builder[^1]))
                {
                    builder.Append(' ');
                }
                continue;
            }

            if (current == ';')
            {
                Add(statements, builder);
                continue;
            }

            builder.Append(current);
        }

        Add(statements, builder);
        return statements;
    }

    static void Add(List<string> target, StringBuilder builder)
    {
        var text = builder.ToString().Trim();
        builder.Clear();
        if (text.Length > 0)
        {
            target.Add(text);
        }
    }
}
