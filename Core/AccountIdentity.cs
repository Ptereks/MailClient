using System.Globalization;

namespace ZennoVibe.MailClient.Core;

/// <summary>
/// Optional name and birth day carried after the refresh token:
/// <c>:First:Last:Day:Year</c>, for example <c>:Matt:Hawkins:17:2000</c>.
/// Any slot may be empty. A missing first name stays an empty slot so it is not
/// read as the last name.
/// </summary>
internal readonly record struct AccountIdentity(string FirstName, string LastName, string BirthDay, string BirthYear)
{
    public static AccountIdentity None { get; } = new("", "", "", "");

    public bool HasAny =>
        FirstName.Length > 0 || LastName.Length > 0 || BirthDay.Length > 0 || BirthYear.Length > 0;
}

internal static class AccountIdentityReader
{
    public static string NameLine(string firstName, string lastName) =>
        string.Join(' ', new[] { firstName, lastName }.Where(value => value.Length > 0));

    public static string BirthLine(string birthDay, string birthYear)
    {
        if (birthDay.Length > 0 && birthYear.Length > 0)
            return "Day " + birthDay + ", year " + birthYear;

        if (birthDay.Length > 0)
            return "Day " + birthDay;

        if (birthYear.Length > 0)
            return "Year " + birthYear;

        return "";
    }

    public static string? Tooltip(string firstName, string lastName, string birthDay, string birthYear)
    {
        var name = NameLine(firstName, lastName);
        var birth = BirthLine(birthDay, birthYear);
        if (name.Length == 0 && birth.Length == 0)
            return null;

        if (name.Length == 0)
            return birth;

        if (birth.Length == 0)
            return name;

        return name + ", " + char.ToLowerInvariant(birth[0]) + birth[1..];
    }

    /// <summary>
    /// Slots written back after the refresh token, up to the last filled one.
    /// Empty slots in front of a later value are kept so first and last name do not trade places.
    /// </summary>
    public static IReadOnlyList<string>? ExportSlots(string firstName, string lastName, string birthDay, string birthYear)
    {
        var slots = new[]
        {
            firstName ?? "",
            lastName ?? "",
            birthDay ?? "",
            birthYear ?? ""
        };

        var lastFilled = -1;
        for (var i = 0; i < slots.Length; i++)
        {
            if (slots[i].Length > 0)
                lastFilled = i;
        }

        if (lastFilled < 0)
            return null;

        var tail = new string[lastFilled + 1];
        Array.Copy(slots, tail, tail.Length);
        return tail;
    }

    /// <summary>
    /// When the fields after the refresh token are a name, a surname, a day and a year,
    /// removes them from <paramref name="parts"/> and returns them. Anything else stays
    /// on the line so an ordinary account is imported as before.
    /// </summary>
    public static bool TryTake(List<string> parts, out AccountIdentity identity, out List<string> accountParts)
    {
        identity = AccountIdentity.None;
        accountParts = parts;

        var refreshAt = -1;
        for (var i = 0; i < parts.Count; i++)
        {
            if (OAuthTokenClassifier.IsRefreshToken(parts[i].Trim()))
                refreshAt = i;
        }

        if (refreshAt < 0 || refreshAt >= parts.Count - 1)
            return false;

        var tail = new List<string>(parts.Count - refreshAt - 1);
        for (var i = refreshAt + 1; i < parts.Count; i++)
            tail.Add(parts[i]);

        if (!TryParse(tail, out identity))
            return false;

        accountParts = new List<string>(refreshAt + 1);
        for (var i = 0; i <= refreshAt; i++)
            accountParts.Add(parts[i]);

        return true;
    }

    private static bool TryParse(List<string> tail, out AccountIdentity identity)
    {
        identity = AccountIdentity.None;
        if (tail.Count == 0 || tail.Count > 4)
            return false;

        if (TryPositional(tail, out identity))
            return true;

        foreach (var field in tail)
        {
            if (field.Trim().Length == 0)
                return false;
        }

        return TrySequence(tail, out identity);
    }

    /// <summary>Slot 0 first name, 1 last name, 2 day, 3 year. An empty slot is a missing value.</summary>
    private static bool TryPositional(List<string> tail, out AccountIdentity identity)
    {
        identity = AccountIdentity.None;
        var first = "";
        var last = "";
        var day = "";
        var year = "";
        var any = false;

        for (var i = 0; i < tail.Count; i++)
        {
            var value = tail[i].Trim();
            if (value.Length == 0)
                continue;

            switch (i)
            {
                case 0 when IsPersonName(value):
                    first = value;
                    break;
                case 1 when IsPersonName(value):
                    last = value;
                    break;
                case 2 when IsBirthDay(value):
                    day = NormalizeDay(value);
                    break;
                case 3 when IsBirthYear(value):
                    year = value;
                    break;
                default:
                    return false;
            }

            any = true;
        }

        if (!any)
            return false;

        identity = new AccountIdentity(first, last, day, year);
        return true;
    }

    /// <summary>
    /// Same order, without empty placeholders: <c>17:2000</c> is a day and a year,
    /// <c>Matt:17:2000</c> is a first name, a day and a year.
    /// </summary>
    private static bool TrySequence(List<string> tail, out AccountIdentity identity)
    {
        identity = AccountIdentity.None;
        var first = "";
        var last = "";
        var day = "";
        var year = "";
        var stage = 0;

        foreach (var field in tail)
        {
            var value = field.Trim();
            if (stage <= 1 && IsPersonName(value))
            {
                if (stage == 0)
                    first = value;
                else
                    last = value;

                stage = stage == 0 ? 1 : 2;
                continue;
            }

            if (stage <= 2 && IsBirthDay(value))
            {
                day = NormalizeDay(value);
                stage = 3;
                continue;
            }

            if (stage <= 3 && IsBirthYear(value))
            {
                year = value;
                stage = 4;
                continue;
            }

            return false;
        }

        if (first.Length == 0 && last.Length == 0 && day.Length == 0 && year.Length == 0)
            return false;

        identity = new AccountIdentity(first, last, day, year);
        return true;
    }

    private static bool IsPersonName(string value)
    {
        if (value.Length == 0 || value.Length > 60)
            return false;

        if (OAuthTokenClassifier.IsRefreshToken(value) ||
            OAuthTokenClassifier.IsAccessToken(value) ||
            OAuthTokenClassifier.IsAppPassword(value))
            return false;

        var letters = 0;
        foreach (var ch in value)
        {
            if (char.IsLetter(ch))
            {
                letters++;
                continue;
            }

            if (ch is '-' or '\'' or '\u2019' or ' ' or '.')
                continue;

            return false;
        }

        return letters > 0;
    }

    private static bool IsBirthDay(string value)
    {
        if (value.Length == 0 || value.Length > 2 || !value.All(char.IsDigit))
            return false;

        var day = int.Parse(value, CultureInfo.InvariantCulture);
        return day >= 1 && day <= 31;
    }

    private static bool IsBirthYear(string value)
    {
        if (value.Length != 4 || !value.All(char.IsDigit))
            return false;

        var year = int.Parse(value, CultureInfo.InvariantCulture);
        return year >= 1900 && year <= 2100;
    }

    private static string NormalizeDay(string value) =>
        int.Parse(value, CultureInfo.InvariantCulture).ToString(CultureInfo.InvariantCulture);
}
