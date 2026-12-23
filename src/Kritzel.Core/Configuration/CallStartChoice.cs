namespace Kritzel.Core.Configuration;

/// <summary>
/// What happens when kritzel notices a call, as the one choice it is to the
/// person in the call. In config.json it is three switches.
/// </summary>
public enum CallStartChoice
{
    /// <summary>kritzel asks at the screen edge and records when nobody answers. The default.</summary>
    AskThenRecord,
    /// <summary>kritzel asks and records only after a Yes.</summary>
    AskAndWait,
    /// <summary>kritzel records at once without asking.</summary>
    RecordAtOnce,
    /// <summary>kritzel records only what somebody starts by hand.</summary>
    Never,
}

public static class CallStart
{
    public static CallStartChoice Read(AppSettings settings) =>
        !settings.AutoRecord.Enabled ? CallStartChoice.Never
        : !settings.MeetingPrompts.AskBeforeRecording ? CallStartChoice.RecordAtOnce
        : settings.MeetingPrompts.StartIfUnanswered ? CallStartChoice.AskThenRecord
        : CallStartChoice.AskAndWait;

    /// <summary>
    /// Writes the choice back into the switches. What a choice does not touch
    /// stays as it was, so turning automatic recording back on in the tray
    /// returns to what the person had before.
    /// </summary>
    public static void ApplyTo(this CallStartChoice choice, AppSettings settings)
    {
        settings.AutoRecord.Enabled = choice != CallStartChoice.Never;
        if (choice == CallStartChoice.Never) return;
        settings.MeetingPrompts.AskBeforeRecording = choice != CallStartChoice.RecordAtOnce;
        if (choice != CallStartChoice.RecordAtOnce) settings.MeetingPrompts.StartIfUnanswered = choice == CallStartChoice.AskThenRecord;
    }
}
