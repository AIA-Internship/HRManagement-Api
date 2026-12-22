using System.Globalization;
using FluentValidation;
using HRManagement.Application.Commands.Timesheet;

namespace HRManagement.Application.Validators.Timesheet;

public class SaveDailyTimesheetValidator : AbstractValidator<SaveDailyTimesheetCommand>
{
    private static readonly string[] AllowedDayTypes = ["working", "off", "holiday", "leave"];

    public SaveDailyTimesheetValidator()
    {
        RuleFor(x => x.RequestDto.Date)
            .NotEmpty().WithMessage("Date is required.")
            .Matches(@"^\d{4}-\d{2}-\d{2}$").WithMessage("Date must be in yyyy-MM-dd format.")
            .Must(BeValidDate).WithMessage("Date is not a valid calendar date.")
            .Must(NotBeFutureDate).WithMessage("Cannot log timesheet entries for future dates.");

        RuleFor(x => x.RequestDto.DayType)
            .NotEmpty().WithMessage("Day type is required.")
            .Must(dt => AllowedDayTypes.Contains((dt ?? string.Empty).Trim().ToLowerInvariant()))
            .WithMessage("DayType must be 'working', 'off', 'holiday', or 'leave'.");

        RuleFor(x => x.RequestDto.Entries)
            .NotNull().WithMessage("Entries list cannot be null.");

        // Validate entries whenever rows are supplied for working days (empty list clears the day)
        When(x => string.Equals(x.RequestDto.DayType?.Trim(), "working", StringComparison.OrdinalIgnoreCase), () =>
        {
            RuleForEach(x => x.RequestDto.Entries)
                .ChildRules(entry =>
                {
                    entry.RuleFor(e => e.DurationMinutes)
                        .GreaterThan(0).WithMessage("Duration must be greater than 0 minutes.")
                        .LessThanOrEqualTo(1440).WithMessage("Duration cannot exceed 1440 minutes (24 hours) per row.");

                    entry.RuleFor(e => e.ProjectId)
                        .GreaterThan(0).WithMessage("Project is required.");

                    entry.RuleFor(e => e.ApplicationUsed)
                        .NotEmpty().WithMessage("Application used is required.")
                        .MaximumLength(200).WithMessage("Application used cannot exceed 200 characters.");

                    entry.RuleFor(e => e.TaskDescription)
                        .NotEmpty().WithMessage("Task description is required.")
                        .MaximumLength(500).WithMessage("Task description cannot exceed 500 characters.");

                    entry.RuleFor(e => e.ProjectLeadId)
                        .GreaterThan(0).WithMessage("Project lead is required.");

                    entry.RuleFor(e => e.Location)
                        .InclusiveBetween(0, 2).WithMessage("Location must be 0 (Office), 1 (WFH), or 2 (Meeting Room).");
                });

            // Validate total duration per day does not exceed 24 hours
            RuleFor(x => x.RequestDto.Entries)
                .Must(entries => entries == null || entries.Sum(e => e.DurationMinutes) <= 1440)
                .WithMessage("Total working duration for the day cannot exceed 24 hours (1440 minutes).");
        });
    }

    private static bool BeValidDate(string? date) =>
        DateOnly.TryParseExact(date, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out _);

    private static bool NotBeFutureDate(string? date)
    {
        if (!DateOnly.TryParseExact(date, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var parsed))
        {
            return true;
        }

        var todayWib = DateOnly.FromDateTime(DateTime.UtcNow.AddHours(7));
        return parsed <= todayWib;
    }
}
