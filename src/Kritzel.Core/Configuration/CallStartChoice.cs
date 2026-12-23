namespace Kritzel.Core.Configuration;

/// <summary>
/// What happens when kritzel notices a call, as one choice: the two switches of
/// <c>meeting_prompts</c> have four combinations, and only three of them mean
/// something different to the person in the call. Without a question, whether an
/// unanswered one would start the notes does not matter.
/// </summary>
public enum CallStartChoice
{
    /// <summary>kritzel asks at the screen edge and records when nobody answers. The default.</summary>
    AskThenRecord,
    /// <summary>kritzel asks and records only after a Yes.</summary>
    AskAndWait,
    /// <summary>kritzel records at once without asking.</summary>
    RecordAtOnce,
}

public static class CallStart
{
    public static readonly IReadOnlyList<CallStartChoice> All =
        [CallStartChoice.AskThenRecord, CallStartChoice.AskAndWait, CallStartChoice.RecordAtOnce];

    public static CallStartChoice Read(MeetingPromptSettings prompts) =>
        !prompts.AskBeforeRecording ? CallStartChoice.RecordAtOnce
        : prompts.StartIfUnanswered ? CallStartChoice.AskThenRecord
        : CallStartChoice.AskAndWait;

    /// <summary>
    /// Writes the choice back into the two switches. Recording at once leaves
    /// <c>start_if_unanswered</c> as it was, so switching the question back on
    /// returns to what the person had before.
    /// </summary>
    public static void ApplyTo(this CallStartChoice choice, MeetingPromptSettings prompts)
    {
        prompts.AskBeforeRecording = choice != CallStartChoice.RecordAtOnce;
        if (choice != CallStartChoice.RecordAtOnce) prompts.StartIfUnanswered = choice == CallStartChoice.AskThenRecord;
    }
}
