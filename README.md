# BloomYear

*Your Year. Your Growth. Your Life.*

A personal web application to plan a year and follow it: goals, tasks, a planner that respects your free hours, habits, finances, reviews and reports.

ASP.NET Core MVC (.NET 10), Identity, EF Core 10 (Code First), SQL Server, Bootstrap 5, Chart.js, FullCalendar, QuestPDF.

## Start it

You need Windows, the [.NET 10 SDK](https://dotnet.microsoft.com/download) and SQL Server LocalDB (included with Visual Studio, or with SQL Server Express). For another SQL Server, see [Configuration](#configuration).

```powershell
dotnet run --project src/BloomYear --launch-profile http
```

Open <http://localhost:5103>. The first start in Development creates the `BloomYear` database, applies the migrations and adds the two demo accounts. In Visual Studio, open `BloomYear.sln` and press F5.

### Demo accounts (Development only)

| Email | Password | Content |
|---|---|---|
| `demo@bloomyear.local` | `Bloom!Demo2026` | Sample data in every module, labelled as such on each page and PDF |
| `guest@bloomyear.local` | `Bloom!Demo2026` | Empty account |

To check data isolation by hand, open a goal as the demo user, copy its address, then open it as the guest: the answer is "404 Not found".

To create your own account, register. In Development no email leaves the computer: messages are stored in `App_Data/mail` and can be read at <http://localhost:5103/DevMail>.

### Database commands

```powershell
dotnet tool restore
dotnet ef database update --project src/BloomYear          # apply the migrations by hand
dotnet ef migrations add <Name> --project src/BloomYear    # after changing an entity
dotnet ef database drop --project src/BloomYear            # deletes ALL data, for a fresh start
```

### Tests

```powershell
dotnet test
```

The 93 unit and integration tests need LocalDB. The integration tests run the real application against temporary databases (`BloomYear_Test_...`), which they delete afterwards. They never touch the `BloomYear` database.

## Modules

| Module | What it does |
|---|---|
| Today | Today's tasks, schedule, habits, goals and warnings, from the database only |
| Year plan, Goals | Yearly theme and monthly focus; goals with milestones, measured or step-based progress |
| Tasks | Priorities, estimates, goal links, postponing, and a history of every change |
| Planner | Weekly availability; proposes time slots, which you accept, adjust or reject |
| Reality Check | Compares required and available hours, finds conflicts, recommends moves to accept or reject |
| Calendar | Events, deadlines, slots and reminders, with drag and drop |
| Habits | Daily, chosen days or n times a week; pauses, consistency and streaks |
| Finance | Income, expenses, budgets and savings goals |
| Assistant | Turns "I want to learn Java" into an editable plan |
| Reviews | Weekly and monthly reviews, filled with the facts of the period |
| Notifications | Deadlines, reminders and more, according to your preferences |
| Analytics | Charts with table views; monthly, annual and goal PDF reports |

## Architecture

One web project with clear layers:

```
src/BloomYear
  Controllers/       HTTP only: read the request, call a service, choose the view
  Services/          business rules, one service per module
  Models/Entities/   database model
  Models/ViewModels/ what the views and forms receive (never an entity)
  Data/              DbContext, ownership rules, demo data
  Infrastructure/    current user, email, background worker, error handling
  Views/, wwwroot/   Razor, CSS and JavaScript
tests/BloomYear.Tests
```

Scheduling rules (`SchedulingService`) and goal progress (`GoalProgress`) use no database and no clock, so they are tested directly.

### Security and data isolation

- Every personal record has a `UserId`. `BloomDbContext` filters every query by the signed-in user, and refuses to save a record that belongs to someone else. Services look up linked records (such as a task's goal) through the same filter. The user id always comes from the authentication cookie, never from a form or URL.
- Someone else's record answers 404, like a record that does not exist.
- Pages are private unless marked public. All forms are protected against CSRF.
- Identity hashes passwords and locks an account for 10 minutes after 5 failed attempts. Sign-in requires a confirmed email address, and authentication forms are rate limited.
- Cookies are HttpOnly, and restricted to HTTPS outside Development. A Content Security Policy blocks external scripts.

### Database relationships

- **User** owns every record below.
- **YearPlan** has up to twelve **MonthlyPlans** and many **Goals**; there is one plan per user and year.
- **Goal** has **Milestones** and **Tasks**. A task may belong to a milestone, a goal, or neither. Deleting a goal keeps its tasks unless you choose otherwise.
- **TaskItem** has **ScheduledBlocks** (accepted time slots) and **PlanSuggestions** (proposals). **TaskHistory** survives the deletion of its task.
- **CalendarEvent** has **Reminders**; a reminder can also stand alone.
- **Habit** has **HabitEntries** (one per day at most) and **HabitPauses**.
- **ExpenseCategory** has **Expenses** and **Budgets** (one per month). A category with expenses cannot be deleted.
- **SavingsGoal** has **SavingsContributions**; its balance is their sum.
- **WeeklyReview** and **MonthlyReview** are unique per period. **Notification** has a unique key per user, which prevents duplicates.

### How the numbers are calculated

- **Goal progress:** 100% when completed. Measured goals: current value / target. Other goals: completed steps / all steps, where the steps are the goal's tasks plus the milestones that have no tasks.
- **Completion rate:** among the tasks due in the period, up to today, the share that is completed.
- **Habit consistency:** check-ins / planned check-ins. Paused days are not planned, and today counts only once checked.
- **Remaining budget:** the month's budgets minus the spending in the categories that have a budget.
- **Planner order:** earliest deadline first. A high-priority task is treated as due 1 day earlier and an urgent one 2 days earlier. Sessions last 15 to 120 minutes and only use free time. Nothing enters the schedule before you accept it.

## Configuration

Settings are in `src/BloomYear/appsettings.json`. Environment variables override them, with `__` between levels. Keep secrets out of the file.

| Setting | Purpose |
|---|---|
| `ConnectionStrings__BloomYear` | SQL Server connection |
| `Smtp__Host`, `Smtp__Port`, `Smtp__User`, `Smtp__Password`, `Smtp__From`, `Smtp__EnableSsl` | Mail server |
| `Database__MigrateOnStartup` | Apply migrations at startup (on in Development only) |
| `Demo__Enabled` | Demo accounts (ignored outside Development) |
| `Notifications__IntervalSeconds` | How often notifications are checked |

**Production** requires a mail server, because accounts are confirmed by email: without `Smtp__Host` the application refuses to start. Apply the migrations, set `AllowedHosts` to your domain and serve the site over HTTPS. Behind a reverse proxy, also configure forwarded headers.

## Limitations

- The assistant follows rules and templates. It is not connected to an AI service, understands English only, and uses a general template for subjects it does not know.
- Notifications appear inside the application. They can also be sent by email if you turn that on in your preferences. There are no push messages.
- Finance entries are typed by hand: there is no bank connection, and changing the currency does not convert amounts.
- Email was tested with a local, unencrypted SMTP server. Test your own provider, including TLS and sign-in, before going live.
- The interface is in English with a light theme only.
- QuestPDF is used under its Community licence. Check its terms before commercial use.
