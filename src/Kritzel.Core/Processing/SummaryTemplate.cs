using System.Globalization;

namespace Kritzel.Core.Processing;

/// <summary>
/// What an AI backend is asked to make of a transcript unless summary.template
/// says otherwise: a short results protocol that reads in a minute.
/// </summary>
/// <remarks>
/// It is kept to a handful of lines because it is also the grey text of the
/// empty template field: people read it there to see what runs when they leave
/// the field alone, and a page of rules was neither read nor easy to adapt. A
/// short prompt also leaves the model less to embroider, and the rules that
/// remain are the ones that keep the note faithful to what was said.
///
/// The layout follows the notes people here already write by hand: a bold
/// title line with the date, the core message as a bold label in the text,
/// and bold lines in place of Markdown headings, because those notes are
/// pasted into mails and OneNote where a heading arrives far too large.
/// Bullets end without a full stop, as in those notes.
///
/// It names no language of its own. <c>SummaryService</c> adds summary.language
/// after it, or the meeting's own language when that is empty, and a second
/// language line here would argue with that one; the German labels are then
/// the model's to translate for a meeting held in English.
///
/// The note's title is the meeting's own: the transcript opens with "# " and
/// the name Outlook or the person gave it, and a model left to itself renames
/// a meeting everyone knows by its calendar entry.
///
/// The line about the calendar appointment is asked for only when its times
/// are given. Today the model is told when the recording started and nothing
/// about the appointment's planned times, so it leaves that line out rather
/// than guessing one; a person's own template or a later version that passes
/// the times along gets the line without a change here.
/// </remarks>
public static class SummaryTemplate
{
    public const string Default = """
        Schreibe aus dem Transkript ein knappes Ergebnisprotokoll in Markdown, wie es ein eingespieltes Projektteam verschickt: sachlich, dicht, nur das Wesentliche.

        **Meetingtitel | TT.MM.JJJJ**
        Kalendertermin laut Outlook: geplant HH:MM–HH:MM Uhr. Aufnahme ab HH:MM Uhr
        **Kernbotschaft:** ein bis drei Sätze
        **Wesentliche Themen & Entscheidungen**
        - **Thema:** Inhalt, Entscheidungen mit Status (beschlossen, nicht offiziell beschlossen, offen)
        **Nächste Schritte**
        - Aufgabe – Verantwortliche(r) – Frist

        Jeder dieser Teile ist ein eigener Absatz. Meetingtitel ist die erste Zeile des Transkripts, wörtlich übernommen, nur bei einem reinen Datum wie „2026.11.14-1844“ ein kurzer Titel aus dem Inhalt; das Datum ist der angegebene Tag der Aufnahme. Die Zeile zum Kalendertermin nur, wenn Beginn und Ende des Termins angegeben sind, sonst weglassen. Fehlt Verantwortliche(r) oder Frist, „offen“ eintragen. Überschriften nur als fette Zeilen, keine #-Überschriften. Kein Stichpunkt endet mit einem Punkt. Abschnitte ohne Inhalt weglassen. Nichts hinzufügen, umdeuten oder ergänzen, nur was gesagt wurde. Namen, Zahlen und Begriffe exakt übernehmen. Keine Einleitung, kein Schluss, direkt mit der Titelzeile beginnen.
        """;

    /// <summary>
    /// What the model is told about when the meeting took place, beside the
    /// template rather than in it, so a person's own template gets the date
    /// too and none has to ask for it. Empty when the start is not known, and
    /// then the model has no date to write and is not asked to find one.
    /// </summary>
    public static string RecordingInstruction(DateTimeOffset? started) =>
        started is { } at
            ? "The recording started on " + at.ToString("dd.MM.yyyy", CultureInfo.InvariantCulture) + " at " + at.ToString("HH:mm", CultureInfo.InvariantCulture) +
              " (local time). The planned times of the calendar appointment are not known."
            : "";

    /// <summary>The instructions with the line about the recording's start added, when it is known.</summary>
    public static string WithRecordingInstruction(string system, DateTimeOffset? started) =>
        started is null ? system : system + "\n\n" + RecordingInstruction(started);
}
