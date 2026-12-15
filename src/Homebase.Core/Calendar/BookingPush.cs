using Homebase.Core.Accounts;
using Microsoft.Extensions.Logging;

namespace Homebase.Core.Calendar;

/// <summary>The phones each person is told on of what's booked with them (docs/calendar.md, The iPhone app).</summary>
public sealed class BookingDevices(ControlDatabase database) : PhoneDevices(database, "calendar_devices");

/// <summary>
/// Tells people's phones that somebody has booked a time with them (docs/calendar.md, The iPhone app): "New booking", and
/// not who, what or when.
/// </summary>
public sealed class BookingPush(BookingDevices devices, HttpClient http, Uri relay, CalendarOptions options, ILogger<BookingPush> logger)
    : PhonePush(devices, http, relay, "booking", "a new booking", options.PushGap, options.Clock, logger);
