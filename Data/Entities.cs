namespace ZennoVibe.MailClient.Data;

using System.ComponentModel;
using System.Runtime.CompilerServices;
using System.Windows;
using LiteDB;
using ZennoVibe.MailClient.Core;

internal enum AccountSyncStatus
{
    Pending,
    Syncing,
    Ready,
    Error
}

internal sealed class AccountEntity : INotifyPropertyChanged
{
    public int Id { get; set; }

    /// <summary>
    /// Position in the import file. Older rows keep 0 until the first launch copies Id,
    /// which is the order those rows were inserted.
    /// </summary>
    public int SourceOrder { get; set; }

    public string Email { get; set; } = "";
    /// <summary>IMAP/SMTP secret: app password when the import line carried one, otherwise the password column.</summary>
    public string Password { get; set; } = "";

    /// <summary>
    /// Account password from the password column, when sign-in uses a separate app password
    /// stored in <see cref="Password"/>. Empty for OAuth accounts and for lines whose
    /// password column is already the app password.
    /// </summary>
    public string MailboxPassword { get; set; } = "";

    public string Phone { get; set; } = "";

    /// <summary>From the account line, after the refresh token. Empty when that line had no name.</summary>
    public string FirstName { get; set; } = "";

    public string LastName { get; set; } = "";

    /// <summary>Day of birth, 1 through 31, with no leading zero. Empty when the line had none.</summary>
    public string BirthDay { get; set; } = "";

    /// <summary>Four-digit year of birth. Empty when the line had none.</summary>
    public string BirthYear { get; set; } = "";

    public string Site { get; set; } = "yahoo";
    public string AccessToken { get; set; } = "";
    public string RefreshToken { get; set; } = "";
    public AuthMode AuthMode { get; set; } = AuthMode.XOAUTH2;

    /// <summary>Import line shape. Older rows stay <see cref="ImportedLineKind.SettingsFormat"/> and are inferred on export.</summary>
    public ImportedLineKind ImportedLineKind { get; set; } = ImportedLineKind.SettingsFormat;

    /// <summary>Higher value is synced before the rest of the run.</summary>
    public int SyncPriority
    {
        get => _syncPriority;
        set => Change(ref _syncPriority, value);
    }

    /// <summary>True after Inbox/Bulk/Spam of this run were stored and are safe to open.</summary>
    public bool PriorityFoldersReady { get; set; }

    public DateTime? AccessTokenExpiresAt { get; set; }
    public DateTime? AccessTokenRefreshedAt { get; set; }
    public string? ActiveProxy { get; set; }
    public AccountSyncStatus Status
    {
        get => _status;
        set
        {
            if (Change(ref _status, value))
                Notify(nameof(StatusToolTip));
        }
    }

    public string? LastError
    {
        get => _lastError;
        set
        {
            if (Change(ref _lastError, value))
                Notify(nameof(StatusToolTip));
        }
    }

    public DateTime? LastSyncAt
    {
        get => _lastSyncAt;
        set
        {
            if (Change(ref _lastSyncAt, value))
                Notify(nameof(StatusToolTip));
        }
    }

    public int LastSyncAttempts
    {
        get => _lastSyncAttempts;
        set
        {
            if (Change(ref _lastSyncAttempts, value))
                Notify(nameof(StatusToolTip));
        }
    }

    public string? LastRetryError
    {
        get => _lastRetryError;
        set
        {
            if (Change(ref _lastRetryError, value))
                Notify(nameof(StatusToolTip));
        }
    }
    public DateTime ImportedAt { get; set; } = DateTime.UtcNow;
    public int? GroupId { get; set; }

    /// <summary>User-written. Import and sync never overwrite it.</summary>
    public string Note
    {
        get => _note;
        set
        {
            if (!Change(ref _note, value))
                return;

            Notify(nameof(HasNote));
            Notify(nameof(NoteToolTip));
        }
    }

    [BsonIgnore]
    public string NoteToolTip =>
        string.IsNullOrWhiteSpace(Note) ? "Add a note" : Note;

    [BsonIgnore]
    public bool HasNote => !string.IsNullOrWhiteSpace(Note);

    [BsonIgnore]
    public string? IdentityToolTip =>
        AccountIdentityReader.Tooltip(FirstName, LastName, BirthDay, BirthYear);

    /// <summary>
    /// MessageLimit used by the last complete sync. Raising the setting triggers one full
    /// metadata rescan so previously skipped older messages can fill the larger window.
    /// </summary>
    public int SyncedMessageLimit { get; set; }

    /// <summary>
    /// True once every stored message has its attachment flag, so later syncs skip the
    /// mailbox-wide BODYSTRUCTURE scan and only inspect newly arrived mail.
    /// </summary>
    public bool AttachmentBackfillDone { get; set; }

    /// <summary>Phase timings of the last sync in milliseconds; shown in the status bar.</summary>
    public int LastTokenMs
    {
        get => _lastTokenMs;
        set => ChangeSyncTiming(ref _lastTokenMs, value);
    }

    public int LastConnectMs
    {
        get => _lastConnectMs;
        set => ChangeSyncTiming(ref _lastConnectMs, value);
    }

    public int LastFoldersMs
    {
        get => _lastFoldersMs;
        set => ChangeSyncTiming(ref _lastFoldersMs, value);
    }

    public int LastStoreMs
    {
        get => _lastStoreMs;
        set => ChangeSyncTiming(ref _lastStoreMs, value);
    }

    [BsonIgnore]
    public string PhaseSummary =>
        LastSyncAt == null
            ? ""
            : "token " + Seconds(LastTokenMs) + " · connect " + Seconds(LastConnectMs) +
              " · folders " + Seconds(LastFoldersMs) + " · store " + Seconds(LastStoreMs);

    internal static string Seconds(int milliseconds) =>
        (milliseconds / 1000.0).ToString("0.0", System.Globalization.CultureInfo.InvariantCulture) + "s";

    /// <summary>Transient grouping key populated when the account list is loaded.</summary>
    [BsonIgnore]
    public AccountGroupKey GroupKey { get; set; } = AccountGroupKey.Ungrouped;

    /// <summary>Transient invisible row used only to make an empty group section visible.</summary>
    [BsonIgnore]
    public bool IsGroupPlaceholder { get; set; }

    [BsonIgnore]
    public string? StatusToolTip
    {
        get
        {
            if (!string.IsNullOrWhiteSpace(LastError))
                return LastError;

            var text = LastSyncAttempts > 1 && !string.IsNullOrWhiteSpace(LastRetryError)
                ? $"Succeeded after {LastSyncAttempts} attempts. First error: {LastRetryError}"
                : null;

            var phases = PhaseSummary;
            if (phases.Length == 0)
                return text;

            return text == null ? "Last sync: " + phases : text + Environment.NewLine + "Last sync: " + phases;
        }
    }

    /// <summary>
    /// Copies the fields a sync changes onto the row the list is showing. The sync works on
    /// its own copy of the account, so the list row has to be told about the new state.
    /// </summary>
    public void CopyListedSyncStateFrom(AccountEntity source)
    {
        Status = source.Status;
        LastError = source.LastError;
        LastSyncAt = source.LastSyncAt;
        LastSyncAttempts = source.LastSyncAttempts;
        LastRetryError = source.LastRetryError;
        LastTokenMs = source.LastTokenMs;
        LastConnectMs = source.LastConnectMs;
        LastFoldersMs = source.LastFoldersMs;
        LastStoreMs = source.LastStoreMs;
        PriorityFoldersReady = source.PriorityFoldersReady;
        ActiveProxy = source.ActiveProxy;
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    private int _syncPriority;
    private AccountSyncStatus _status = AccountSyncStatus.Pending;
    private string? _lastError;
    private DateTime? _lastSyncAt;
    private int _lastSyncAttempts;
    private string? _lastRetryError;
    private string _note = "";
    private int _lastTokenMs;
    private int _lastConnectMs;
    private int _lastFoldersMs;
    private int _lastStoreMs;

    private bool Change<T>(ref T field, T value, [CallerMemberName] string? propertyName = null)
    {
        if (EqualityComparer<T>.Default.Equals(field, value))
            return false;

        field = value;
        Notify(propertyName);
        return true;
    }

    private void ChangeSyncTiming(ref int field, int value, [CallerMemberName] string? propertyName = null)
    {
        if (!Change(ref field, value, propertyName))
            return;

        Notify(nameof(StatusToolTip));
    }

    private void Notify([CallerMemberName] string? propertyName = null)
    {
        var handler = PropertyChanged;
        if (handler == null)
            return;

        // Sync writes these properties on worker threads. Bindings are applied on the UI thread.
        var dispatcher = Application.Current?.Dispatcher;
        if (dispatcher != null && !dispatcher.CheckAccess())
        {
            dispatcher.BeginInvoke(() => handler(this, new PropertyChangedEventArgs(propertyName)));
            return;
        }

        handler(this, new PropertyChangedEventArgs(propertyName));
    }
}

internal sealed class AccountGroupEntity
{
    public int Id { get; set; }
    public string Name { get; set; } = "";
    public string NormalizedName { get; set; } = "";
    public bool IsExpanded { get; set; } = true;
}

/// <summary>Binding value used by WPF's grouped collection view.</summary>
internal sealed record AccountGroupKey(int? Id, string Name, bool IsExpanded, int AccountCount)
{
    public static AccountGroupKey Ungrouped { get; } = new(null, "Ungrouped", true, 0);
}

internal sealed class FolderEntity
{
    public int Id { get; set; }
    public int AccountId { get; set; }
    public string FullName { get; set; } = "";
    public string DisplayName { get; set; } = "";
    public int MessageCount { get; set; }
    public int ReadCount { get; set; }
    public bool ReadCountKnown { get; set; }

    [BsonIgnore]
    public string ReadSummary => ReadCountKnown
        ? $"{ReadCount} of {MessageCount} read"
        : $"{MessageCount} total · sync";

    [BsonIgnore]
    public string CountToolTip => ReadCountKnown
        ? $"{DisplayName}: {ReadCount} read messages out of {MessageCount} total."
        : $"{DisplayName}: {MessageCount} total messages. Sync to update the read count.";

    /// <summary>
    /// IMAP UIDVALIDITY. When the server changes it, every stored uid for this folder is
    /// meaningless and the folder has to be fetched from scratch.
    /// </summary>
    public uint UidValidity { get; set; }

    /// <summary>Highest uid already stored, so the next sync only asks for what arrived after it.</summary>
    public uint LastUid { get; set; }
}

/// <summary>
/// Message metadata only. Bodies live in <see cref="MessageBodyEntity"/> so that listing a
/// mailbox does not read megabytes of mail text per query.
/// </summary>
internal sealed class MessageEntity
{
    public int Id { get; set; }
    public int AccountId { get; set; }
    public int FolderId { get; set; }
    public uint Uid { get; set; }
    public string Subject { get; set; } = "";
    public string From { get; set; } = "";
    public string To { get; set; } = "";
    public DateTime DateUtc { get; set; }
    public bool IsRead { get; set; }
    public bool HasAttachments { get; set; }
    public bool AttachmentInfoKnown { get; set; }
    public List<string> AttachmentFileNames { get; set; } = [];
    public string Preview { get; set; } = "";
    public string SearchText { get; set; } = "";

    /// <summary>RFC 5322 Message-Id without angle brackets; empty for rows synced by older builds.</summary>
    public string MessageId { get; set; } = "";

    /// <summary>
    /// The References header of the message (ids without angle brackets, oldest first), so a
    /// reply can carry the whole thread. Empty for the first message of a thread and for
    /// rows synced by older builds.
    /// </summary>
    public List<string> References { get; set; } = [];

    /// <summary>The thread a reply to this message belongs to: its References plus its own id.</summary>
    [BsonIgnore]
    public IReadOnlyList<string> ThreadReferences
    {
        get
        {
            var chain = new List<string>(References.Where(id => !string.IsNullOrWhiteSpace(id)));
            if (!string.IsNullOrWhiteSpace(MessageId) && !chain.Contains(MessageId))
                chain.Add(MessageId);
            return chain;
        }
    }

    /// <summary>
    /// False while only metadata is stored. The body is then downloaded the first time the
    /// message is opened, which keeps a sync down to one command per folder.
    /// </summary>
    public bool BodyLoaded { get; set; }

    /// <summary>
    /// True when the sync saw the BODYSTRUCTURE and recorded which MIME parts hold the
    /// readable body. Opening such a message costs one FETCH instead of two.
    /// </summary>
    public bool BodyPartsKnown { get; set; }

    /// <summary>IMAP part specifier of the text/plain body ("" for a single-part message); null when absent or oversized.</summary>
    public string? TextPartSpecifier { get; set; }

    /// <summary>IMAP part specifier of the text/html body; null when absent or oversized.</summary>
    public string? HtmlPartSpecifier { get; set; }

    /// <summary>RFC822.SIZE reported by the server; 0 for rows synced by older builds.</summary>
    public long Size { get; set; }

    [BsonIgnore]
    public string AttachmentSummary => AttachmentFileNames is { Count: > 0 } names
        ? $"Attachments ({names.Count}): {string.Join(", ", names)}"
        : "";
}

/// <summary>
/// Every address the app has seen, either as an imported account or on a synced message.
/// Notes are user-written and are never touched by a sync.
/// </summary>
internal sealed class ContactEntity
{
    public int Id { get; set; }
    public string Email { get; set; } = "";
    public string DisplayName { get; set; } = "";
    public string Note { get; set; } = "";
    public bool IsOwnAccount { get; set; }
    public int SeenCount { get; set; }
    public DateTime LastSeenUtc { get; set; }

    [BsonIgnore]
    public string NoteOrHint => Note.Length > 0 ? Note : "no note";
}

internal sealed class MessageBodyEntity
{
    /// <summary>Same value as the owning <see cref="MessageEntity.Id"/>.</summary>
    public int Id { get; set; }
    public int AccountId { get; set; }
    public string TextBody { get; set; } = "";
    public string HtmlBody { get; set; } = "";
}

internal readonly record struct ContactSeed(
    string Email,
    string DisplayName,
    bool IsOwnAccount,
    int SeenCount,
    DateTime LastSeenUtc);

internal readonly record struct MessageBody(string Text, string Html)
{
    public static MessageBody Empty { get; } = new("", "");
}

internal sealed class AppSettingsEntity
{
    public int Id { get; set; } = 1;
    public string ProxyFile { get; set; } = "";
    public string SourceFile { get; set; } = "";
    public string SourceFormat { get; set; } = AccountFormat.Default;
    public string ExtraFormatTags { get; set; } = "";
    public int Threads { get; set; } = 50;
    public double MessagesPaneWeight { get; set; } = 3;
    public double PreviewPaneWeight { get; set; } = 1;
    public double ComposePaneWeight { get; set; } = 2;
    public double AccountsColumnWeight { get; set; } = 25;
    public double FoldersColumnWeight { get; set; } = 17;
    public double MailColumnWeight { get; set; } = 58;
    public double MessageFromColumnWidth { get; set; } = 300;
    public double MessageSubjectColumnWidth { get; set; } = 300;
    public double MessageDateColumnWidth { get; set; } = 144;
    public double MessageAttachmentColumnWidth { get; set; } = 38;
    public double AddressEmailColumnWidth { get; set; } = 300;
    public double AddressNoteColumnWidth { get; set; } = 420;
    public double AddressMessagesColumnWidth { get; set; } = 90;
    public double AddressLastSeenColumnWidth { get; set; } = 110;

    /// <summary>Toggled by the Compose checkbox in Settings. Off by default.</summary>
    public bool ComposeVisible { get; set; }

    /// <summary>
    /// When on, the message window fetches remote images, fonts, video and stylesheets
    /// through the account proxy. Off by default so a sender never sees the real IP.
    /// </summary>
    public bool LoadMedia { get; set; }

    /// <summary>
    /// Account exports write the access token into the line. Off by default, so an account
    /// is exported with its refresh token only.
    /// </summary>
    public bool ExportAccessToken { get; set; }

    /// <summary>
    /// Newest messages taken from the whole mailbox during the initial history load. Already
    /// stored mail remains, and later syncs append every newly arrived message.
    /// </summary>
    public int MessageLimit { get; set; } = 200;

    /// <summary>0 file order, 1 A to Z, 2 Z to A. See <see cref="AccountSortMode"/>.</summary>
    public int AccountSort { get; set; }
}
