using Homebase.Core.Accounts;
using Microsoft.Extensions.Logging;

namespace Homebase.Core.Mail;

/// <summary>The phones each person's new-mail notifications go to (docs/mail.md, Notifications).</summary>
public sealed class MailDevices(ControlDatabase database) : PhoneDevices(database, "mail_devices");

/// <summary>Tells people's phones that new mail has come (docs/mail.md, Notifications): "New mail", and nothing about it.</summary>
public sealed class MailPush(MailDevices devices, HttpClient http, Uri relay, MailOptions options, ILogger<MailPush> logger)
    : PhonePush(devices, http, relay, null, "new mail", options.PushGap, options.Clock, logger);
