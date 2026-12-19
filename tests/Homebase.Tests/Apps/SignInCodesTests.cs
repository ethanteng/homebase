using Homebase.Core.Apps;

namespace Homebase.Tests.Apps;

/// <summary>Telling mail that lets somebody into an account from mail that only sounds like it.</summary>
public sealed class SignInCodesTests
{
    [Theory]
    [InlineData("Your verification code", "Use 482913 to finish signing in.")]
    [InlineData("482913 is your Google verification code", "")]
    [InlineData("G-482913 is your Google verification code", "Don’t share it.")]
    [InlineData("Your Apple Account code", "Your Apple Account verification code is: 482 913")]
    [InlineData("Finish signing in", "Enter this security code: K7QX29P")]
    [InlineData("Finish signing in", "Your verification code is 4 8 2 9 1 3")]
    [InlineData("Finish signing in", "Your verification code is 48 29 13")]
    [InlineData("Your one-time passcode", "4829")]
    [InlineData("Sign in", "482913 is your login code. It expires in ten minutes.")]
    [InlineData("Tu código", "Tu código de verificación es 482913")]
    [InlineData("Votre code de connexion", "Saisissez 482913")]
    [InlineData("Ihr Bestätigungscode", "482913")]
    [InlineData("認証コード", "482913")]
    // Not downloaded yet: the subject is all there is.
    [InlineData("Your security code", null)]
    public void A_sign_in_code_is_held_back(string subject, string? text) =>
        Assert.Equal("Looks like a sign-in code", SignInCodes.LooksLike(subject, text));

    [Theory]
    [InlineData("Reset your password", "Choose the button below.")]
    [InlineData("Password reset request", null)]
    [InlineData("Forgot your password?", "")]
    [InlineData("Account help", "To reset your Example password, go to https://example.test/reset?key=abc")]
    public void A_password_reset_is_held_back(string subject, string? text) =>
        Assert.Equal("Looks like a password reset", SignInCodes.LooksLike(subject, text));

    [Theory]
    [InlineData("Your magic link")]
    [InlineData("Sign in to Example")]
    [InlineData("Confirm your email address")]
    public void A_sign_in_link_is_held_back(string subject) => Assert.Equal("Looks like a sign-in link", SignInCodes.LooksLike(subject, "Here it is."));

    [Theory]
    [InlineData("Re: Estimate for the roof", "The total is $14,820, and we can start on 03/14/2027. Call 415-555-0134.")]
    // A booking's confirmation code is what somebody asks an AI to find.
    [InlineData("Your flight to Lisbon", "Confirmation code: K7QX29. Departs March 11, 2027 at 18:40.")]
    [InlineData("Invoice 2207", "Invoice 220714 is due. Use offer code SAVE2027 next time.")]
    [InlineData("What we shipped in 2026", "We rewrote how verification codes are sent this year, © 2026.")]
    [InlineData("Dinner on Friday", "The gate code is on the fridge.")]
    [InlineData("Your flight to Lisbon", "Confirmation code: 4 8 2 9 1 3")]
    [InlineData("Uncloud security update", "Read about verification code settings in 2026 12 months after release.")]
    [InlineData("Uncloud support", "For verification code help, call 415-555-0134.")]
    [InlineData("Password manager newsletter", "Ten tips for strong passwords.")]
    [InlineData(null, null)]
    public void Other_mail_isnt(string? subject, string? text) => Assert.Null(SignInCodes.LooksLike(subject, text));

    [Fact]
    public void What_a_long_message_says_further_down_isnt_gone_by()
    {
        var text = new string('a', SignInCodes.Read) + " Your verification code is 482913";
        Assert.Null(SignInCodes.LooksLike("Our news", text));
    }
}
