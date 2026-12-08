namespace Homebase.Core.Mail;

/// <summary>
/// The colors a mail account is marked with, wherever the apps show which account a mailbox or a conversation is in
/// (docs/mail.md, Account colors). A fixed few, each of which reads in light and dark alike. A new account takes the
/// first none of the person's other accounts has, and they can choose another.
/// </summary>
public static class MailColors
{
    public static readonly IReadOnlyList<string> All = ["blue", "orange", "green", "purple", "pink", "teal", "amber", "slate"];

    /// <summary>
    /// How many there were before they could be chosen, when the web app gave them out in the order accounts were
    /// connected and went round again after these. Accounts from then keep the color they were shown with.
    /// </summary>
    public const int Before = 6;

    public static bool IsColor(string? color) => color is not null && All.Contains(color);

    /// <summary>The first color none of these has; once every one is taken, round again.</summary>
    public static string Next(IReadOnlyCollection<string?> taken) =>
        All.FirstOrDefault(color => !taken.Contains(color)) ?? All[taken.Count % All.Count];
}
