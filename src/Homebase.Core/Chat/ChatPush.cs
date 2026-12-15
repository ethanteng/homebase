using Homebase.Core.Accounts;
using Microsoft.Extensions.Logging;

namespace Homebase.Core.Chat;

/// <summary>
/// The phones each person's chat notifications go to (docs/chat.md, Notifications): the same push address Mail registers,
/// kept apart so each can be turned off on its own.
/// </summary>
public sealed class ChatDevices(ControlDatabase database) : PhoneDevices(database, "chat_devices");

/// <summary>
/// Tells people's phones that a message has come for them (docs/chat.md, Notifications): "New message", and nobody's
/// name nor anything anybody wrote.
/// </summary>
public sealed class ChatPush(ChatDevices devices, HttpClient http, Uri relay, ChatOptions options, ILogger<ChatPush> logger)
    : PhonePush(devices, http, relay, "chat", "a new message", options.PushGap, options.Clock, logger);
