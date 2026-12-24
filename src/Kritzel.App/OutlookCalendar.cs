using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;
using Kritzel.Core.Calendar;
using Microsoft.Win32;

namespace Kritzel.App;

/// <summary>
/// Reads appointments from classic Outlook on this computer, for a meeting's
/// name and the people invited to it. It needs no administrator rights and no
/// sign-in of its own: it asks the Outlook the person already uses, through the
/// automation interface every classic Outlook has. The new Outlook has none,
/// and is simply not read.
/// </summary>
/// <remarks>
/// Reading attendees or addresses is what can make Outlook's security guard ask
/// whether a program may read them. The attendees are therefore read only when
/// the guard would not ask, which by default is the case on a computer with a
/// current virus scanner, and otherwise not at all: a question on the screen
/// in the middle of a call is worse than a meeting without names.
/// </remarks>
internal static class OutlookCalendar
{
    private const int CalendarFolder = 9; // olFolderCalendar
    private const int MostAppointments = 200;
    private const int ResourceRecipient = 3; // olResource
    private const int ExchangeUser = 0; // olExchangeUserAddressEntry
    private const int ExchangeList = 1; // olExchangeDistributionListAddressEntry
    private const int ExchangeRemoteUser = 5; // olExchangeRemoteUserAddressEntry
    private const int OutlookList = 11; // olOutlookDistributionListAddressEntry
    // PR_DISPLAY_TYPE_EX: Exchange's own word on whether an entry is a room or equipment.
    private const string DisplayTypeEx = "http://schemas.microsoft.com/mapi/proptag/0x39050003";
    private const int Room = 7;
    private const int Equipment = 8;
    private static readonly TimeSpan Patience = TimeSpan.FromSeconds(12);
    // Somewhat less than the patience, so a slow address book ends the read
    // with what it has rather than being abandoned with nothing.
    private static readonly TimeSpan AttendeeBudget = TimeSpan.FromSeconds(9);

    /// <summary>
    /// The appointments touching the given span, or none when Outlook is not
    /// there, has no profile, or does not answer in time. Never throws: a
    /// recording is kept and named by its timestamp whatever the calendar does.
    /// </summary>
    /// <param name="withLocation">
    /// Reads the places too. Only the visible guest needs them, for the meeting's
    /// link, so without the guest kritzel does not look at them.
    /// </param>
    public static Task<IReadOnlyList<CalendarEvent>> ReadAsync(DateTimeOffset from, DateTimeOffset to, bool withLocation = false) =>
        RunAsync<IReadOnlyList<CalendarEvent>>(mapi => Appointments((object)mapi, from.LocalDateTime, to.LocalDateTime, withLocation).Select(pair => pair.Event).ToArray(), []);

    /// <summary>
    /// The recipients of the appointment a recording over this span belongs to,
    /// matched as the meeting's name is, or none. Never throws either.
    /// </summary>
    public static Task<IReadOnlyList<CalendarRecipient>> ReadAttendeesAsync(DateTimeOffset start, DateTimeOffset end) =>
        RunAsync<IReadOnlyList<CalendarRecipient>>((mapi, application) =>
        {
            if (!Trusted((object)application)) return [];
            List<(CalendarEvent Event, object Item)> appointments = Appointments((object)mapi, (start - MeetingMatcher.DefaultTolerance).LocalDateTime, (end + MeetingMatcher.DefaultTolerance).LocalDateTime);
            var best = MeetingMatcher.Best(appointments.Select(pair => pair.Event), start, end);
            var match = appointments.FirstOrDefault(pair => ReferenceEquals(pair.Event, best));
            return match.Item is null ? [] : Recipients(match.Item);
        }, []);

    /// <summary>Outlook through the interface the rest of kritzel reads attendees by.</summary>
    public sealed class Source : IAttendeeSource
    {
        public Task<IReadOnlyList<CalendarRecipient>> ReadAsync(DateTimeOffset start, DateTimeOffset end) => ReadAttendeesAsync(start, end);
    }

    private static Task<T> RunAsync<T>(Func<dynamic, T> read, T nothing) => RunAsync<T>((mapi, _) => (T)read(mapi), nothing);

    private static Task<T> RunAsync<T>(Func<dynamic, dynamic, T> read, T nothing)
    {
        var completion = new TaskCompletionSource<T>(TaskCreationOptions.RunContinuationsAsynchronously);
        // Outlook's objects want a single-threaded apartment, which no
        // thread-pool thread is.
        var thread = new Thread(() =>
        {
            try { completion.TrySetResult(WithOutlook(read, nothing)); }
            catch (Exception exception)
            {
                App.WriteCrashLog(exception);
                completion.TrySetResult(nothing);
            }
        }) { IsBackground = true, Name = "kritzel Outlook calendar" };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        // An Outlook stuck behind a dialog of its own must not hold a prompt up.
        return Task.WhenAny(completion.Task, Task.Delay(Patience)).ContinueWith(
            _ => completion.Task.IsCompletedSuccessfully ? completion.Task.Result : nothing,
            TaskScheduler.Default);
    }

    private static T WithOutlook<T>(Func<dynamic, dynamic, T> read, T nothing)
    {
        if (!HasProfile() || Type.GetTypeFromProgID("Outlook.Application") is not { } type) return nothing;
        var wasRunning = Process.GetProcessesByName("OUTLOOK").Length > 0;
        dynamic? application = null;
        try
        {
            application = Activator.CreateInstance(type);
            if (application is null) return nothing;
            dynamic mapi = application.GetNamespace("MAPI");
            // Logging on explicitly, with the dialog switched off, keeps an Outlook
            // started only for this question from asking which profile to use on
            // a computer set to prompt for one. An Outlook already open is logged
            // on, and this changes nothing for it.
            // Should the logon itself be refused, the calendar is still asked as before.
            try { mapi.Logon(Type.Missing, Type.Missing, false, false); }
            catch (Exception exception) when (exception is COMException or Microsoft.CSharp.RuntimeBinder.RuntimeBinderException) { }
            return read(mapi, application);
        }
        finally
        {
            if (application is not null)
            {
                // An Outlook started only for this question is closed again; one
                // the person had open is left exactly as it was.
                if (!wasRunning)
                {
                    try { application.Quit(); }
                    catch (Exception exception) when (exception is COMException or Microsoft.CSharp.RuntimeBinder.RuntimeBinderException) { }
                }
                Marshal.FinalReleaseComObject(application);
            }
        }
    }

    private static List<(CalendarEvent Event, object Item)> Appointments(object session, DateTime from, DateTime to, bool withLocation = false)
    {
        dynamic mapi = session;
        dynamic items = mapi.GetDefaultFolder(CalendarFolder).Items;
        // In this order: sorted first, or recurring meetings are not expanded
        // into the occurrences that actually fall in the span.
        items.Sort("[Start]");
        items.IncludeRecurrences = true;
        // Restrict reads dates the way Windows is set to write them.
        var culture = CultureInfo.CurrentCulture;
        var filter = $"[Start] < '{to.ToString("g", culture)}' AND [End] > '{from.ToString("g", culture)}'";
        var events = new List<(CalendarEvent, object)>();
        foreach (dynamic item in items.Restrict(filter))
        {
            if (events.Count >= MostAppointments) break;
            try
            {
                events.Add((Event((object)item, withLocation), item));
            }
            catch (Exception exception) when (Ignorable(exception))
            {
                // Something in the calendar that is not an appointment.
            }
        }
        return events;
    }

    /// <summary>One appointment as kritzel keeps it. Any object with an appointment's properties will do.</summary>
    internal static CalendarEvent Event(object appointment, bool withLocation)
    {
        dynamic item = appointment;
        DateTime start = item.Start;
        DateTime end = item.End;
        return new CalendarEvent(
            (string?)item.Subject ?? "",
            new DateTimeOffset(DateTime.SpecifyKind(start, DateTimeKind.Local)),
            new DateTimeOffset(DateTime.SpecifyKind(end, DateTimeKind.Local)),
            (bool)item.AllDayEvent,
            withLocation ? Location(appointment) : null);
    }

    /// <summary>The place, or null when there is none or Outlook does not say; the appointment is still one without it.</summary>
    private static string? Location(object appointment)
    {
        dynamic item = appointment;
        try { return (string?)item.Location is { Length: > 0 } place ? place : null; }
        catch (Exception exception) when (Ignorable(exception)) { return null; }
    }

    /// <summary>
    /// Whether Outlook lets this program read addresses without asking the
    /// person. Outlook calls a program outside it untrusted even where its guard
    /// would let the program through, so its own answer is only the first
    /// look; the guard's settings and the virus scanner decide the rest.
    /// </summary>
    private static bool Trusted(object outlook)
    {
        dynamic application = outlook;
        try
        {
            if (Retry(() => (bool)application.IsTrusted)) return true;
        }
        catch (Exception exception) when (Ignorable(exception)) { }
        return !GuardAsks(SecurityValue("PromptOOMAddressInformationAccess", policyOnly: true), SecurityValue("ObjectModelGuard", policyOnly: false), AntivirusStates());
    }

    /// <summary>
    /// Whether Outlook's guard would put its question on the screen for a
    /// program reading addresses. An administrator's rule for address access
    /// decides first (2 lets programs through); then the guard's own setting
    /// (2 never asks, 1 always asks); left at its default, it asks only when
    /// no virus scanner is on and up to date. Not knowing counts as asking.
    /// </summary>
    internal static bool GuardAsks(int? addressPolicy, int? objectModelGuard, IReadOnlyList<int>? antivirusStates)
    {
        if (addressPolicy is { } policy) return policy != 2;
        if (objectModelGuard is 2) return false;
        if (objectModelGuard is 1) return true;
        // Windows Security Center packs a product's state into bits: 0x1000 on,
        // and nothing in 0xF0 when its signatures are current.
        return antivirusStates is null || !antivirusStates.Any(state => ((state >> 12) & 0xF) == 1 && ((state >> 4) & 0xF) == 0);
    }

    private static int? SecurityValue(string name, bool policyOnly)
    {
        string[] machine = policyOnly
            ? [@"SOFTWARE\Policies\Microsoft\Office\16.0\Outlook\Security"]
            : [@"SOFTWARE\Policies\Microsoft\Office\16.0\Outlook\Security", @"SOFTWARE\Microsoft\Office\16.0\Outlook\Security",
               @"SOFTWARE\Microsoft\Office\ClickToRun\REGISTRY\MACHINE\Software\Microsoft\Office\16.0\Outlook\Security"];
        try
        {
            using (var user = Registry.CurrentUser.OpenSubKey(@"Software\Policies\Microsoft\Office\16.0\Outlook\Security"))
                if (user?.GetValue(name) is int fromUser) return fromUser;
            foreach (var path in machine)
            {
                using var key = Registry.LocalMachine.OpenSubKey(path);
                if (key?.GetValue(name) is int value) return value;
            }
        }
        catch (Exception exception) when (exception is System.Security.SecurityException or UnauthorizedAccessException or System.IO.IOException) { }
        return null;
    }

    /// <summary>Whether a virus scanner is on and up to date, as one state in the bits <see cref="GuardAsks"/> reads, or null when Windows does not say.</summary>
    private static IReadOnlyList<int>? AntivirusStates() =>
        WscGetSecurityProviderHealth(AntivirusProvider, out var health) == 0 ? [health == 0 ? 0x061000 : 0] : null;

    private const uint AntivirusProvider = 4;

    /// <summary>Asked of Windows directly: this answers in milliseconds and needs none of the rights the full product list does.</summary>
    [DllImport("wscapi.dll")]
    private static extern int WscGetSecurityProviderHealth(uint provider, out int health);

    /// <summary>
    /// The organizer and the required and optional attendees, rooms left out,
    /// small distribution lists opened up, until the cap or the time budget is
    /// reached. Whatever one entry refuses costs that entry and no more.
    /// </summary>
    private static List<CalendarRecipient> Recipients(object item)
    {
        dynamic appointment = item;
        var watch = Stopwatch.StartNew();
        var result = new List<CalendarRecipient>();
        bool Full() => result.Count >= AttendeeNames.MaximumAttendees || watch.Elapsed > AttendeeBudget;
        try
        {
            dynamic? organizer = Retry(() => appointment.GetOrganizer());
            if (organizer is not null) AddEntry(result, (object)organizer, AttendeeRole.Organizer, null, Full);
        }
        catch (Exception exception) when (Ignorable(exception)) { }
        dynamic recipients;
        try { recipients = Retry(() => appointment.Recipients); }
        catch (Exception exception) when (Ignorable(exception)) { return result; }
        int count;
        try { count = Retry(() => (int)recipients.Count); }
        catch (Exception exception) when (Ignorable(exception)) { return result; }
        for (var index = 1; index <= count && !Full(); index++)
        {
            try
            {
                dynamic recipient = Retry(() => recipients.Item(index));
                int type = Retry(() => (int)recipient.Type);
                if (type == ResourceRecipient) continue;
                var role = type == 2 ? AttendeeRole.Optional : AttendeeRole.Required;
                string? name = Retry(() => (string?)recipient.Name);
                dynamic? entry = null;
                try { entry = Retry(() => recipient.AddressEntry); }
                catch (Exception exception) when (Ignorable(exception)) { }
                if (entry is null)
                {
                    result.Add(new CalendarRecipient(role, name, Retry(() => (string?)recipient.Address)));
                    continue;
                }
                AddEntry(result, (object)entry, role, name, Full);
            }
            catch (Exception exception) when (Ignorable(exception)) { }
        }
        return result;
    }

    /// <summary>One address book entry: a person, or the members of a list small enough to be worth it.</summary>
    private static void AddEntry(List<CalendarRecipient> result, object addressEntry, AttendeeRole role, string? shownName, Func<bool> full)
    {
        dynamic entry = addressEntry;
        int userType = -1;
        try { userType = Retry(() => (int)entry.AddressEntryUserType); }
        catch (Exception exception) when (Ignorable(exception)) { }
        if (userType is ExchangeList or OutlookList)
        {
            foreach (var member in Members(addressEntry, userType))
            {
                if (full()) return;
                try { AddEntry(result, member, role, null, full); }
                catch (Exception exception) when (Ignorable(exception)) { }
            }
            return;
        }
        string? name = shownName;
        try { name ??= Retry(() => (string?)entry.Name); }
        catch (Exception exception) when (Ignorable(exception)) { }
        string? address = null;
        try { address = Retry(() => (string?)entry.Address); }
        catch (Exception exception) when (Ignorable(exception)) { }
        string? first = null, last = null;
        var resource = false;
        if (userType is ExchangeUser or ExchangeRemoteUser)
        {
            try
            {
                dynamic? user = Retry(() => entry.GetExchangeUser());
                if (user is not null)
                {
                    first = Retry(() => (string?)user.FirstName);
                    last = Retry(() => (string?)user.LastName);
                    address = Retry(() => (string?)user.PrimarySmtpAddress) ?? address;
                }
            }
            catch (Exception exception) when (Ignorable(exception)) { }
            try
            {
                var displayType = Retry(() => Convert.ToInt32(entry.PropertyAccessor.GetProperty(DisplayTypeEx), CultureInfo.InvariantCulture)) & 0xFF;
                resource = displayType is Room or Equipment;
            }
            catch (Exception exception) when (Ignorable(exception) || exception is FormatException or OverflowException) { }
        }
        result.Add(new CalendarRecipient(role, name, address, first, last, resource));
    }

    /// <summary>The members of a distribution list, or none when it is larger than the cap.</summary>
    private static List<object> Members(object addressEntry, int userType)
    {
        dynamic entry = addressEntry;
        var members = new List<object>();
        try
        {
            dynamic? entries = userType == ExchangeList
                ? Retry(() => entry.GetExchangeDistributionList()?.GetExchangeDistributionListMembers())
                : Retry(() => entry.Members);
            if (entries is null) return members;
            int count = Retry(() => (int)entries.Count);
            if (count > AttendeeNames.MaximumListMembers) return members;
            for (var index = 1; index <= count; index++) members.Add((object)Retry(() => entries.Item(index)));
        }
        catch (Exception exception) when (Ignorable(exception)) { }
        return members;
    }

    /// <summary>
    /// Asks again a few times when Outlook is busy with something of its own and
    /// rejects the call, which it does for a moment while it syncs or shows a
    /// window; anything else is passed on at once.
    /// </summary>
    private static T Retry<T>(Func<T> call)
    {
        for (var attempt = 0; ; attempt++)
        {
            try { return call(); }
            catch (COMException exception) when (attempt < 4 && exception.HResult is unchecked((int)0x80010001) or unchecked((int)0x8001010A))
            {
                Thread.Sleep(150 * (attempt + 1));
            }
        }
    }

    private static bool Ignorable(Exception exception) =>
        exception is COMException or Microsoft.CSharp.RuntimeBinder.RuntimeBinderException or InvalidCastException or InvalidComObjectException;

    /// <summary>
    /// Whether classic Outlook has ever been set up for this person. Asked of an
    /// Outlook with no profile, the automation interface opens the account
    /// wizard on the screen — in the middle of a call, for a name.
    /// </summary>
    private static bool HasProfile()
    {
        try
        {
            using var profiles = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Office\16.0\Outlook\Profiles");
            return profiles is not null && profiles.SubKeyCount > 0;
        }
        catch (Exception exception) when (exception is System.Security.SecurityException or UnauthorizedAccessException or System.IO.IOException)
        {
            return false;
        }
    }
}
