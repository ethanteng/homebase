using Homebase.Core.Accounts;
using Microsoft.Extensions.Logging;

namespace Homebase.Core.Calls;

/// <summary>The phones each person is told on of somebody at a room of theirs (docs/calls.md, The iPhone app).</summary>
public sealed class CallDevices(ControlDatabase database) : PhoneDevices(database, "call_devices");

/// <summary>
/// Tells people's phones that somebody is at a room of theirs, waiting for somebody from the household (docs/calls.md, The
/// iPhone app): "Somebody is at your room", and not who, or which. Only while they still are: nobody's fetched to an empty
/// door.
/// </summary>
public sealed class CallPush(CallDevices devices, CallService calls, HttpClient http, Uri relay, CallOptions options, ILogger<CallPush> logger)
    : PhonePush(devices, http, relay, "call", "somebody at a room", options.PushGap, options.Clock, logger)
{
    protected override bool Worth(string userId) => calls.IsWaitedFor(userId);
}
