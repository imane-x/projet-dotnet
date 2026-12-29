using System.ComponentModel.DataAnnotations;

namespace BloomYear.Models.Entities;

public enum LifeCategory
{
    Education, Career,
    [Display(Name = "Personal development")] PersonalDevelopment,
    Finance,
    [Display(Name = "Health and well-being")] Health,
    Relationships, Hobbies, Other
}
public enum Priority { Low, Medium, High, Urgent }
public enum GoalStatus { Draft, Active, Paused, Completed, Abandoned, Archived }
public enum ProgressMode
{
    [Display(Name = "Completed steps (tasks and milestones)")] Steps,
    [Display(Name = "A number I update myself")] Measured
}
public enum TaskState
{
    [Display(Name = "To do")] ToDo,
    [Display(Name = "In progress")] InProgress,
    Completed, Postponed
}
public enum TaskAction { Created, Completed, Reopened, Rescheduled, [Display(Name = "Status changed")] StatusChanged }
public enum HabitFrequency
{
    [Display(Name = "Every day")] Daily,
    [Display(Name = "A number of times per week")] Weekly,
    [Display(Name = "Specific days")] Custom
}
public enum SuggestionKind { TimeBlock, Reschedule }
public enum SuggestionStatus { Pending, Accepted, Rejected }
public enum NotificationType
{
    [Display(Name = "Upcoming task")] TaskDue,
    [Display(Name = "Overdue task")] TaskOverdue,
    [Display(Name = "Event")] Event,
    [Display(Name = "Weekly review")] WeeklyReview,
    [Display(Name = "Monthly review")] MonthlyReview,
    [Display(Name = "Goal deadline")] GoalDue,
    Reminder
}
public enum ProposalStatus { None, Pending, Accepted, Rejected }
