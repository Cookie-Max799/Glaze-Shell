namespace GlazeShell.Core.Calendar;

public enum PlannerEntryKind { Event, Task, Note }
public enum PlannerCategory { Personal, Work, Study, Health, Other }
public enum PlannerRepeat { None, Daily, Weekdays, Weekly, Monthly, Yearly }

public sealed record PlannerEntry(
    Guid Id,
    string Title,
    string Details,
    PlannerEntryKind Kind,
    PlannerCategory Category,
    DateOnly StartDate,
    DateOnly EndDate,
    TimeOnly? StartTime = null,
    TimeOnly? EndTime = null,
    PlannerRepeat Repeat = PlannerRepeat.None,
    DateOnly? RepeatUntil = null,
    int? ReminderMinutes = null,
    DateOnly? ReminderAcknowledgedDate = null,
    bool Completed = false)
{
    public const int TitleLimit = 120;
    public const int DetailsLimit = 3000;

    public bool IsValid() =>
        Id != Guid.Empty && !string.IsNullOrWhiteSpace(Title) && Title.Length <= TitleLimit &&
        Details is not null && Details.Length <= DetailsLimit && Enum.IsDefined(Kind) &&
        Enum.IsDefined(Category) && Enum.IsDefined(Repeat) && StartDate.Year is >= 1900 and <= 9998 &&
        EndDate >= StartDate && EndDate.Year <= 9998 &&
        (EndTime is not { } end || StartTime is { } start && (EndDate != StartDate || end >= start)) &&
        (Repeat == PlannerRepeat.None ? RepeatUntil is null :
            Kind == PlannerEntryKind.Event && StartDate == EndDate && (RepeatUntil is null || RepeatUntil >= StartDate)) &&
        (ReminderMinutes is null || (Kind != PlannerEntryKind.Note && ReminderMinutes is >= 0 and <= 1440)) &&
        (Kind == PlannerEntryKind.Task || !Completed);
}
