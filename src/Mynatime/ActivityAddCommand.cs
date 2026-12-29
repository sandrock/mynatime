
namespace Mynatime.CLI;

using Mynatime.Client;
using Mynatime.Domain;
using Mynatime.Infrastructure;
using Newtonsoft.Json.Linq;
using Spectre.Console;
using System;
using System.Globalization;
using System.Text.RegularExpressions;
using static Mynatime.Infrastructure.MynatimeConstants;

/// <summary>
/// Stages an activity by start and end time, or a duration for each specified date.
/// </summary>
public class ActivityAddCommand : Command
{
    private readonly List<DateTime> additionalDates = new();

    public ActivityAddCommand(IConsoleApp app, IManatimeWebClient client, IAnsiConsole console)
        : base(app, console)
    {
        this.TimeZoneLocal = app.TimeZoneLocal;
    }

    public static string[] Args { get; } = new string[] { "add", "create", };

    public TimeZoneInfo TimeZoneLocal { get; set; }
    public DateTime? StartTimeLocal { get; set; }
    public DateTime? EndTimeLocal { get; set; }
    public decimal? DurationHours { get; set; }
    public string? CategoryArg { get; set; }
    public string? Comment { get; set; }

    public override CommandDescription Describe()
    {
        var describe = base.Describe();
        describe.Title = "Add activity";
        describe.AddCommandPattern(ActivityCommand.Args[0] + " " + Args[0] + " [date...] <duration> [category]", "adds an activity for each date");
        describe.AddCommandPattern(ActivityCommand.Args[0] + " " + Args[0] + " <date> <time-start> [date-end] <time-end> [category]", "adds an activity");
        return describe;
    }

    public override bool MatchArg(string arg)
    {
        return ConsoleApp.MatchArg(arg, ActivityCommand.Args);
    }

    public override bool ParseArgs(IConsoleApp app, string[] args, out int consumedArgs, out Command? command)
    {
        var i = -1;
        if (++i >= args.Length || !this.MatchArg(args[i]))
        {
            goto error;
        }

        if (++i >= args.Length || !ConsoleApp.MatchArg(args[i], Args))
        {
            goto error;
        }

        bool acceptStartTime = true, acceptEndTime = false;
        Match match;
        var errors = 0;
        for (++i; i < args.Length; i++)
        {
            var arg = args[i];
            var nextArg = (i + 1) < args.Length ? args[i + 1] : default(string);

            string? value = null;
            if (ConsoleApp.MatchArg(arg, "--message") || ConsoleApp.MatchShortArg(arg, "-m", out value))
            {
                if (value != null)
                {
                    this.Comment = value;
                }
                else if (nextArg != null)
                {
                    this.Comment = nextArg;
                    i++;
                }
                else
                {
                    errors++;
                    this.Console.WriteLine("Argument must be followed by a message. ");
                }
            }
            else if (DateTime.TryParseExact(arg, DateFormat, CultureInfo.InvariantCulture, DateTimeStyles.AssumeLocal, out var date))
            {
                if (this.StartTimeLocal == null)
                {
                    this.StartTimeLocal = date;
                }
                else if (acceptStartTime)
                {
                    // Before a start time, each date gets the same duration.
                    this.additionalDates.Add(date);
                }
                else if (acceptEndTime && this.EndTimeLocal == null && this.DurationHours == null)
                {
                    this.EndTimeLocal = date;
                }
                else
                {
                    goto error;
                }
            }
            else if (Regex.IsMatch(arg, @"^\d{4}-\d{1,2}-\d{1,2}$"))
            {
                // An invalid date must not be treated as a category.
                this.Console.WriteLine("Invalid date: " + arg);
                goto error;
            }
            else if (this.DurationHours == null && (acceptStartTime || acceptEndTime) && (match = TimeRegex.Match(arg)).Success)
            {
                if (this.additionalDates.Count > 1)
                {
                    goto error;
                }

                // The older range syntax also allows both dates before the two times.
                if (this.additionalDates.Count == 1)
                {
                    this.EndTimeLocal = this.additionalDates[0];
                    this.additionalDates.Clear();
                }

                var hours = int.Parse(match.Groups[1].Value, NumberStyles.Integer, CultureInfo.InvariantCulture);
                var minutes = int.Parse(match.Groups[2].Value, NumberStyles.Integer, CultureInfo.InvariantCulture);
                var duration = new TimeSpan(0, hours, minutes, 0);
                if (acceptStartTime)
                {
                    acceptStartTime = false;
                    acceptEndTime = true;
                    if (this.StartTimeLocal != null)
                    {
                        this.StartTimeLocal = this.StartTimeLocal.Value.Add(duration);
                    }
                    else
                    {
                        this.StartTimeLocal = this.App.TimeNowLocal.Date.Add(duration);
                    }
                }
                else
                {
                    acceptEndTime = false;
                    if (this.EndTimeLocal != null)
                    {
                        this.EndTimeLocal = this.EndTimeLocal.Value.Add(duration);
                    }
                    else
                    {
                        this.EndTimeLocal = this.StartTimeLocal!.Value.Date.Add(duration);
                    }
                }
            }
            else if (this.DurationHours == null && this.EndTimeLocal == null && DurationRegex.IsMatch(arg))
            {
                if (!decimal.TryParse(arg.Replace(',', '.'), NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var hours)
                    || hours <= 0 || hours > NewActivityItemPage.MaxDurationHours)
                {
                    goto error;
                }

                this.DurationHours = hours;
            }
            else if (this.CategoryArg == null)
            {
                // A trailing integer may be a category alias. The profile is loaded after parsing.
                if (this.additionalDates.Count > 0 && DurationRegex.IsMatch(arg) && !arg.All(char.IsAsciiDigit))
                {
                    goto error;
                }

                this.CategoryArg = arg;
            }
            else
            {
                goto error;
            }
        }

        if (this.additionalDates.Count > 0 && this.DurationHours == null)
        {
            this.Console.WriteLine("Please specify a duration in decimal hours for all dates.");
            goto error;
        }

        if (errors > 0 || (acceptEndTime && this.EndTimeLocal != null))
        {
            goto error;
        }

        ////ok:
        consumedArgs = args.Length;
        command = this;
        return true;

        error:
        consumedArgs = 0;
        command = null;
        return false;
    }

    public override async Task Run()
    {
        var profile = this.App.CurrentProfile;
        if (profile == null)
        {
            Console.WriteLine("No current profile. ");
            return;
        }

        var transaction = profile.Transaction;
        if (transaction == null)
        {
            Console.WriteLine("Current profile does not allow changes. ");
            return;
        }

        MynatimeProfileDataActivityCategory? category = null;
        if (this.CategoryArg != null)
        {
            if (profile.Data?.ActivityCategories == null)
            {
                this.Console.WriteLine("Please run \"act cat refresh\" before adding activity items. ");
                return;
            }

            var categories = profile.Data.ActivityCategories.Items.ToList();

            var categoriesByAlias = categories
               .Where(x => this.CategoryArg.Equals(x.Alias, StringComparison.OrdinalIgnoreCase))
               .ToArray();
            if (categoriesByAlias.Length == 1)
            {
                category = categoriesByAlias[0];
            }
            else if (this.additionalDates.Count > 0 && this.CategoryArg.All(char.IsAsciiDigit))
            {
                // Never fuzzy-match a second duration to an unrelated category.
                var exact = categories.Where(x => x.Name == this.CategoryArg).ToArray();
                if (exact.Length != 1)
                {
                    this.Console.WriteLine("Expected one duration and an optional category. Unknown number: " + this.CategoryArg);
                    this.App.ExitCode = 2;
                    return;
                }

                category = exact[0];
            }

            if (category == null)
            {
                var searchResult = await ActivityCategoryCommand.SearchItems(categories, this.CategoryArg, true);
                var search = searchResult.Select(x => x.Item).ToList();
                if (search.Count == 0)
                {
                    this.Console.WriteLine("No such category " + this.CategoryArg);
                    return;
                }
                else if (search.Count == 1)
                {
                    category = search[0];
                }
                else
                {
                    this.Console.WriteLine("Too many possibilities for category \"" + this.CategoryArg + "\": " + string.Join(", ", search));
                    return;
                }
            }

            if (category == null)
            {
                this.Console.WriteLine("Category selection failed");
                return;
            }
        }

        if (this.DurationHours == null && (this.StartTimeLocal == null || this.EndTimeLocal == null))
        {
            Console.WriteLine("Please specify the start and end time (using the time format) or the duration (in decimal hours). ");
            return;
        }

        var firstDate = (this.StartTimeLocal ?? this.App.TimeNowLocal).Date;
        var targetDates = new HashSet<DateTime>();
        var newItems = new List<JObject>();
        foreach (var date in this.additionalDates.Prepend(firstDate))
        {
            var page = new NewActivityItemPage
            {
                ActivityId = category?.Id,
                DateStart = date,
                DateEnd = this.EndTimeLocal,
                Comment = this.Comment,
                Duration = this.DurationHours?.ToInvariantString(),
            };
            if (this.DurationHours == null)
            {
                page.InAt = this.StartTimeLocal?.TimeOfDay;
                page.OutAt = this.EndTimeLocal?.TimeOfDay;
            }

            var item = page.ToTransactionItem(null, this.App.TimeNowUtc);
            transaction.Add(item);
            targetDates.Add(date);
            newItems.Add(item.Element);
        }

        await this.App.PersistProfile(profile);

        var sourceMap = new Dictionary<JObject, ActivityItemWrapper>();
        var manager = ActivityRenderer.LoadActivities(profile, sourceMap);
        var newWrappers = newItems.Select(item => sourceMap[item]).ToHashSet();
        ActivityRenderer.WriteActivitiesTable(
            this.Console,
            profile,
            manager.AllActivities,
            filter: w => targetDates.Contains(w.Item.DateStart?.Date ?? this.App.TimeNowLocal.Date),
            annotate: w => newWrappers.Contains(w) ? "[green]>[/]" : string.Empty);
    }
}
