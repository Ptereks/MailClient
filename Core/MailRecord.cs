using System.Text;
using ZennoVibe.MailClient.Data;

namespace ZennoVibe.MailClient.Core;

internal sealed class MailRecord
{
    public string Email { get; private set; } = "";

    /// <summary>Secret used to sign in. An app password from the last column replaces the account password here.</summary>
    public string Password { get; private set; } = "";

    /// <summary>
    /// Account password from the password column, kept when sign-in uses a separate app password.
    /// Empty when the password column itself is the app password.
    /// </summary>
    public string MailboxPassword { get; private set; } = "";

    public string Phone { get; private set; } = "";
    public string AccessToken { get; private set; } = "";
    public string RefreshToken { get; private set; } = "";
    public string FirstName { get; private set; } = "";
    public string LastName { get; private set; } = "";
    public string BirthDay { get; private set; } = "";
    public string BirthYear { get; private set; } = "";

    /// <summary>True when this line carried a name or a birth day after the refresh token.</summary>
    public bool HasIdentity { get; private set; }

    public ImportedLineKind LineKind { get; private set; } = ImportedLineKind.SettingsFormat;

    public static MailRecord Parse(string line, string format, char delimiter)
    {
        var columns = SplitDelimitedLine(format, delimiter)
            .Select(AccountFormat.NormalizeKey)
            .Where(x => x.Length > 0)
            .ToList();

        if (columns.Count == 0)
            throw new FormatException("Account format is empty.");

        var parts = SplitDelimitedLine(line, delimiter);
        AccountIdentityReader.TryTake(parts, out var identity, out parts);
        var lastPart = parts.Count > 0 ? parts[^1].Trim() : "";
        // mail:password:phone:<16-letter app password> is one column shorter than the OAuth format.
        var trailingAppPassword = OAuthTokenClassifier.IsAppPassword(lastPart);
        // mail:password — the second field is the sign-in password, whatever its length.
        var twoColumnPassword = parts.Count == 2 &&
                                parts[0].Trim().Contains('@') &&
                                lastPart.Length > 0 &&
                                !OAuthTokenClassifier.IsRefreshToken(lastPart) &&
                                !OAuthTokenClassifier.IsAccessToken(lastPart);
        if (parts.Count < columns.Count)
        {
            var hasTrailingRefresh = parts.Count >= 4 &&
                                     OAuthTokenClassifier.IsRefreshToken(lastPart);
            if (!hasTrailingRefresh && !trailingAppPassword && !twoColumnPassword)
            {
                throw new FormatException(
                    $"Expected at least {columns.Count} columns ({format}) but got {parts.Count}. Line: {line}");
            }
        }

        var record = new MailRecord
        {
            FirstName = identity.FirstName,
            LastName = identity.LastName,
            BirthDay = identity.BirthDay,
            BirthYear = identity.BirthYear,
            HasIdentity = identity.HasAny
        };
        var accessFromColumns = "";
        var refreshFromColumns = "";

        for (var i = 0; i < columns.Count && i < parts.Count; i++)
        {
            var value = parts[i].Trim();

            switch (columns[i])
            {
                case "mail":
                    record.Email = value;
                    break;
                case "password":
                    record.Password = value;
                    break;
                case "phone":
                    record.Phone = value;
                    break;
                case "access_token":
                    accessFromColumns = value;
                    break;
                case "refresh_token":
                    refreshFromColumns = value;
                    break;
            }
        }

        (record.AccessToken, record.RefreshToken) = OAuthTokenClassifier.Resolve(
            parts,
            columns,
            accessFromColumns,
            refreshFromColumns);

        // The app password may have landed in a token column because the line is one field short.
        var appPassword = "";
        if (trailingAppPassword)
            appPassword = OAuthTokenClassifier.NormalizeAppPassword(lastPart);
        else if (record.RefreshToken.Length == 0 && OAuthTokenClassifier.IsAppPassword(accessFromColumns))
            appPassword = OAuthTokenClassifier.NormalizeAppPassword(accessFromColumns);
        else if (!OAuthTokenClassifier.IsRefreshToken(record.RefreshToken) &&
                 OAuthTokenClassifier.IsAppPassword(refreshFromColumns))
            appPassword = OAuthTokenClassifier.NormalizeAppPassword(refreshFromColumns);

        if (appPassword.Length > 0)
        {
            if (record.AccessToken == lastPart || record.AccessToken == appPassword)
                record.AccessToken = "";
            if (record.RefreshToken == lastPart || record.RefreshToken == appPassword)
                record.RefreshToken = "";

            if (!string.Equals(record.Password, appPassword, StringComparison.Ordinal))
                record.MailboxPassword = record.Password;

            record.Password = appPassword;
        }

        if (record.Email.Length == 0)
            throw new FormatException("Mail column is empty. Line: " + line);

        if (!record.Email.Contains('@'))
            throw new FormatException("Mail column is not an email address: " + record.Email);

        record.LineKind = twoColumnPassword
            ? ImportedLineKind.MailAndPassword
            : appPassword.Length > 0 && record.RefreshToken.Length == 0
                ? ImportedLineKind.MailPasswordPhoneApp
                : ImportedLineKind.SettingsFormat;

        if (record.RefreshToken.Length == 0)
        {
            if (record.Password.Length == 0)
            {
                throw new FormatException(
                    "App password (password column) is required when refresh token is empty. Line: " + line);
            }

            return record;
        }

        if (!OAuthTokenClassifier.IsRefreshToken(record.RefreshToken))
            throw new FormatException("Refresh token was not recognized in the last column. Line: " + line);

        return record;
    }

    public static char DetectDelimiter(string format) =>
        format.Contains(':') ? ':' : ',';

    private static List<string> SplitDelimitedLine(string line, char delimiter)
    {
        var result = new List<string>();
        var current = new StringBuilder();
        var inQuotes = false;

        for (var i = 0; i < line.Length; i++)
        {
            var c = line[i];
            if (c == '"')
            {
                if (inQuotes && i + 1 < line.Length && line[i + 1] == '"')
                {
                    current.Append('"');
                    i++;
                }
                else
                {
                    inQuotes = !inQuotes;
                }
            }
            else if (c == delimiter && !inQuotes)
            {
                result.Add(current.ToString());
                current.Clear();
            }
            else
            {
                current.Append(c);
            }
        }

        result.Add(current.ToString());
        return result;
    }

    /// <summary>
    /// Replaces OAuth token fields in an existing account line, keeping all other columns unchanged.
    /// </summary>
    public static string ReplaceOAuthTokens(string line, AccountEntity account, string format)
    {
        var delimiter = DetectDelimiter(format);
        var columns = AccountFormat.ParseFormatSequence(format).Select(x => x.Key).ToList();
        var parts = SplitDelimitedLine(line, delimiter);

        for (var i = 0; i < columns.Count && i < parts.Count; i++)
        {
            switch (columns[i])
            {
                case "access_token":
                    parts[i] = account.AccessToken;
                    break;
                case "refresh_token":
                    parts[i] = account.RefreshToken;
                    break;
            }
        }

        if (parts.Count > 0 && OAuthTokenClassifier.IsRefreshToken(parts[^1].Trim()))
            parts[^1] = account.RefreshToken;

        if (parts.Count >= 2)
        {
            var beforeRefresh = parts[^2].Trim();
            if (OAuthTokenClassifier.IsAccessToken(beforeRefresh))
                parts[^2] = account.AccessToken;
        }

        for (var i = 0; i < parts.Count; i++)
        {
            var trimmed = parts[i].Trim();
            if (trimmed == account.RefreshToken || !OAuthTokenClassifier.IsAccessToken(trimmed))
                continue;

            parts[i] = account.AccessToken;
            break;
        }

        return string.Join(delimiter, parts);
    }

    /// <summary>
    /// Writes a stored name and birth day back immediately after the refresh token.
    /// Lines with no refresh token, and accounts with no identity, are returned unchanged.
    /// </summary>
    public static string AppendIdentity(string line, AccountEntity account, char delimiter)
    {
        var slots = AccountIdentityReader.ExportSlots(
            account.FirstName,
            account.LastName,
            account.BirthDay,
            account.BirthYear);
        if (slots == null)
            return line;

        var parts = SplitDelimitedLine(line, delimiter);
        var refreshAt = -1;
        for (var i = 0; i < parts.Count; i++)
        {
            if (OAuthTokenClassifier.IsRefreshToken(parts[i].Trim()))
                refreshAt = i;
        }

        if (refreshAt < 0)
            return line;

        var merged = new List<string>(parts.Count + slots.Count);
        for (var i = 0; i <= refreshAt; i++)
            merged.Add(parts[i]);

        merged.AddRange(slots);
        for (var i = refreshAt + 1; i < parts.Count; i++)
            merged.Add(parts[i]);

        return string.Join(delimiter, merged.Select(value => Escape(value, delimiter)));
    }

    private static string Escape(string value, char delimiter)
    {
        if (!value.Contains(delimiter) &&
            !value.Contains('"') &&
            !value.Contains('\r') &&
            !value.Contains('\n'))
        {
            return value;
        }

        return '"' + value.Replace("\"", "\"\"") + '"';
    }
}
