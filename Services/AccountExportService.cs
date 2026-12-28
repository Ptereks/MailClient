using System.IO;
using ZennoVibe.MailClient.Core;
using ZennoVibe.MailClient.Data;

namespace ZennoVibe.MailClient.Services;

internal sealed class AccountExportService
{
    public AccountSaveResult SaveAll(
        MailDatabase db,
        string filePath,
        string format,
        bool includeAccessToken,
        AccountSortMode sort)
    {
        return SaveAccounts(
            db.Accounts.FindAll().ToList(),
            filePath,
            format,
            includeAccessToken,
            sort,
            GroupNames(db));
    }

    /// <summary>
    /// Accounts whose last sync succeeded. Each line is written the way that account was imported:
    /// <c>mail:password</c>, <c>mail:password:phone:app_password</c>, or the Settings column order.
    /// </summary>
    public AccountSaveResult SaveLive(
        MailDatabase db,
        string filePath,
        string format,
        bool includeAccessToken,
        AccountSortMode sort)
    {
        // IsGroupPlaceholder is not stored, so it must not appear in a LiteDB query.
        var live = db.Accounts
            .Find(x => x.Status == AccountSyncStatus.Ready)
            .ToList();
        return SaveAccounts(live, filePath, format, keepImportedShape: true, includeAccessToken, sort, GroupNames(db));
    }

    public AccountSaveResult SaveAccounts(
        IReadOnlyList<AccountEntity> accounts,
        string filePath,
        string format,
        bool includeAccessToken,
        AccountSortMode sort,
        IReadOnlyDictionary<int, string> groupNames) =>
        SaveAccounts(accounts, filePath, format, keepImportedShape: false, includeAccessToken, sort, groupNames);

    public static Dictionary<int, string> GroupNames(MailDatabase db) =>
        db.AccountGroups.FindAll().ToDictionary(x => x.Id, x => x.Name);

    private AccountSaveResult SaveAccounts(
        IReadOnlyList<AccountEntity> accounts,
        string filePath,
        string format,
        bool keepImportedShape,
        bool includeAccessToken,
        AccountSortMode sort,
        IReadOnlyDictionary<int, string> groupNames)
    {
        var ordered = AccountOrdering.ForExport(accounts, sort, groupNames);
        var columns = AccountFormat.ParseFormatSequence(format);
        if (!includeAccessToken)
            columns = columns.Where(column => column.Key != "access_token").ToList();
        var delimiter = MailRecord.DetectDelimiter(format);
        var lines = ordered
            .Select(account => MailRecord.AppendIdentity(
                keepImportedShape
                    ? FormatImported(account) ?? FormatAccount(account, columns, delimiter)
                    : FormatAccount(account, columns, delimiter),
                account,
                delimiter))
            .ToArray();

        var directory = Path.GetDirectoryName(filePath);
        if (!string.IsNullOrWhiteSpace(directory))
            Directory.CreateDirectory(directory);

        // Replace atomically enough that a failed write does not destroy an existing export.
        var tempPath = filePath + ".tmp";
        File.WriteAllLines(tempPath, lines);
        File.Move(tempPath, filePath, overwrite: true);

        return new AccountSaveResult(filePath, ordered.Count);
    }

    /// <summary>
    /// The short import shapes. Null means the account uses the Settings column order.
    /// Rows imported before the shape was stored are recognized from the fields they kept.
    /// </summary>
    private static string? FormatImported(AccountEntity account)
    {
        var kind = account.ImportedLineKind;
        if (kind == ImportedLineKind.SettingsFormat)
        {
            if (!string.IsNullOrEmpty(account.RefreshToken) || !string.IsNullOrEmpty(account.AccessToken))
                return null;

            if (!string.IsNullOrEmpty(account.MailboxPassword))
                kind = ImportedLineKind.MailPasswordPhoneApp;
            else if (string.IsNullOrEmpty(account.Phone) && AuthRouter.IsAppPassword(account))
                kind = ImportedLineKind.MailAndPassword;
            else
                return null;
        }

        var signIn = account.Password ?? "";
        var mailbox = string.IsNullOrEmpty(account.MailboxPassword) ? signIn : account.MailboxPassword;

        return kind switch
        {
            ImportedLineKind.MailAndPassword =>
                string.Join(':', new[] { account.Email, signIn }.Select(value => Escape(value, ':'))),
            ImportedLineKind.MailPasswordPhoneApp =>
                string.Join(':', new[] { account.Email, mailbox, account.Phone ?? "", signIn }.Select(value => Escape(value, ':'))),
            _ => null
        };
    }

    private static string FormatAccount(
        AccountEntity account,
        IReadOnlyList<FormatFieldItem> columns,
        char delimiter)
    {
        var values = columns.Select(column => column.Key switch
        {
            "mail" => account.Email,
            "password" => string.IsNullOrEmpty(account.MailboxPassword) ? account.Password : account.MailboxPassword,
            "phone" => account.Phone,
            "access_token" => account.AccessToken,
            // The app password rides in the refresh column only so a later import finds it again.
            "refresh_token" => account.RefreshToken.Length == 0 &&
                               account.MailboxPassword.Length > 0 &&
                               account.MailboxPassword != account.Password
                ? account.Password
                : account.RefreshToken,
            _ => ""
        });

        return string.Join(delimiter, values.Select(value => Escape(value, delimiter)));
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

internal readonly record struct AccountSaveResult(string FilePath, int AccountCount);

internal enum AccountSortMode
{
    Source = 0,
    EmailAscending = 1,
    EmailDescending = 2
}

internal static class AccountOrdering
{
    public static List<AccountEntity> ForList(
        IEnumerable<AccountEntity> accounts,
        AccountSortMode mode,
        IReadOnlyDictionary<int, string> groupNames) =>
        Arrange(accounts, mode, groupNames).ToList();

    public static List<AccountEntity> ForExport(
        IEnumerable<AccountEntity> accounts,
        AccountSortMode mode,
        IReadOnlyDictionary<int, string> groupNames) =>
        Arrange(accounts, mode, groupNames).Where(x => !x.IsGroupPlaceholder).ToList();

    /// <summary>
    /// Named groups by name, ungrouped last, then the active account sort inside each group.
    /// The account list and every export use this same sequence.
    /// </summary>
    private static IOrderedEnumerable<AccountEntity> Arrange(
        IEnumerable<AccountEntity> accounts,
        AccountSortMode mode,
        IReadOnlyDictionary<int, string> groupNames)
    {
        var ordered = accounts
            .OrderBy(x => InNamedGroup(x, groupNames) ? 0 : 1)
            .ThenBy(x => GroupLabel(x, groupNames), StringComparer.OrdinalIgnoreCase);

        return mode switch
        {
            AccountSortMode.EmailAscending => ordered
                .ThenBy(x => x.Email, StringComparer.OrdinalIgnoreCase)
                .ThenBy(x => x.Id),
            AccountSortMode.EmailDescending => ordered
                .ThenByDescending(x => x.Email, StringComparer.OrdinalIgnoreCase)
                .ThenBy(x => x.Id),
            _ => ordered
                .ThenBy(x => x.SourceOrder > 0 ? x.SourceOrder : x.Id)
                .ThenBy(x => x.Id)
        };
    }

    private static bool InNamedGroup(AccountEntity account, IReadOnlyDictionary<int, string> groupNames) =>
        account.GroupId is int id && groupNames.ContainsKey(id);

    private static string GroupLabel(AccountEntity account, IReadOnlyDictionary<int, string> groupNames) =>
        account.GroupId is int id && groupNames.TryGetValue(id, out var name) ? name : "";
}
