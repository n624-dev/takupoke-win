using System.Globalization;
using System.Text.RegularExpressions;
using Takupoke.Core;
using Xunit;
using static Takupoke.Core.Localization;

namespace Takupoke.Core.Tests;

public sealed class LocalizationTests
{
    private static readonly Regex Japanese = new(@"[\u3000-\u30ff\u3400-\u9fff\uff00-\uffef]");
    private static void InEnglish(Action action) { using (Localization.Use(AppLanguage.English)) action(); }

    [Theory]
    [InlineData("system", "ja-JP", AppLanguage.Japanese)]
    [InlineData("system", "en-US", AppLanguage.English)]
    [InlineData("system", "en", AppLanguage.English)]
    [InlineData("system", "EN-gb", AppLanguage.English)]
    [InlineData("system", "fr-FR", AppLanguage.Japanese)]
    [InlineData("system", "", AppLanguage.Japanese)]
    [InlineData("ja", "en-US", AppLanguage.Japanese)]
    [InlineData("en", "ja-JP", AppLanguage.English)]
    public void TheSettingWinsAndOtherLanguagesFallBackToJapanese(string setting, string system, AppLanguage expected) =>
        Assert.Equal(expected, Resolve(setting, system));

    [Fact]
    public void JapaneseIsShownAsWritten()
    {
        Assert.Equal(AppLanguage.Japanese, Localization.Language);
        Assert.Equal("設定", Tr("設定")); Assert.Equal("3件", Trf($"{3}件")); Assert.Equal("5行目：架空", Tr("5行目：架空"));
    }

    [Fact]
    public void EnglishFillsValuesAndCounts() => InEnglish(() =>
    {
        Assert.Equal("Monday", DateText.FullWeekday(1));
        var run = new FileCheckRun([MaterialKind.Timetable], false, DateTimeOffset.UnixEpoch);
        foreach (var (step, label) in new[] { (FileCheckStep.Acquiring, "downloading"), (FileCheckStep.CheckingDigest, "checking for changes"),
            (FileCheckStep.Parsing, "reading"), (FileCheckStep.Saving, "saving") })
        {
            run.Report(MaterialKind.Timetable, step);
            Assert.Equal("Regular Timetable: " + label, run.ProgressDetail);
        }
        Assert.Equal("Settings", Tr("設定")); Assert.Equal("Settings", Tr(Key("設定")));
        Assert.Equal("1 item", Trf($"{1}件")); Assert.Equal("0 items", Trf($"{0}件")); Assert.Equal("2 items", Trf($"{2}件"));
        Assert.Equal("1,234 bytes", Trf($"{1234L:N0}バイト"));
        Assert.Equal("1 day left", Trf($"まで あと{1}日")); Assert.Equal("12 days left", Trf($"まで あと{12}日"));
        // Text of the school or the user is a value, never a key, and braces in it are plain characters.
        Assert.Equal("Edit {0}架空リンク", Trf($"{"{0}架空リンク"}の編集"));
        Assert.Equal("架空科目A", Tr("架空科目A")); Assert.Equal("", Tr(""));
    });

    [Fact]
    public void SavedMessagesAreTranslatedWhenShown() => InEnglish(() =>
    {
        foreach (var code in Enum.GetValues<ChangeErrorCode>())
        {
            var message = Tr(ChangeParseException.MessageFor(code));
            var row = Tr(ChangeParseException.MessageFor(code, 7));
            Assert.Equal("Row 7: " + message, row);
            // Only words quoted from the school's workbook stay Japanese.
            Assert.DoesNotMatch(Japanese, Regex.Replace(message, "“[^”]*”|\\([^)]*\\)", ""));
        }
        Assert.Equal("Enter the calendar’s URL. Your calendars were not changed.", Tr("カレンダーのURLを入力してください。登録は変更していません。"));
    });

    [Fact]
    public void ALanguageUsedInOneCallDoesNotReachOthers()
    {
        InEnglish(() => Assert.True(Localization.IsEnglish));
        Assert.False(Localization.IsEnglish);
    }

    [Fact]
    public void DatesFollowTheLanguageInJapanTime()
    {
        Assert.Equal("08:50\n〜\n09:35", DisplayText.PeriodTime(new("08:50", "09:35")));
        InEnglish(() => Assert.Equal("08:50\n–\n09:35", DisplayText.PeriodTime(new("08:50", "09:35"))));
        var day = new DateOnly(2032, 4, 5); var instant = DateTimeOffset.Parse("2032-04-04T23:05:00Z", CultureInfo.InvariantCulture);
        string[] Shown() => [DateText.Full(day), DateText.Full("2032-04-05"), DateText.Full("4月ごろ"), DateText.FullWithWeekday(day), DateText.MonthDay(day),
            DateText.MonthDayWithWeekday(day), DateText.Numeric(day) + DateText.NumericWeekday(day), DateText.Weekday(1), DateText.Weekday(7), DateText.WeekdayName(5),
            DateText.DateTime(instant), DateText.Saved("2032/04/05 08:05"), DateText.Saved("2032/04/05"), DateText.Saved("架空"),
            DateText.Period(day, day), DateText.Period(day, new(2032, 4, 9)), DateText.Period(day, new(2032, 5, 1)), DateText.Period(day, new(2033, 1, 2)), DateText.Times("08:50", "09:35")];
        Assert.Equal(["2032年4月5日", "2032年4月5日", "4月ごろ", "2032年4月5日（月）", "4月5日", "4月5日（月）", "4/5(月)", "月", "日", "金曜",
            "2032年4月5日 08:05", "2032年4月5日 08:05", "2032年4月5日", "架空",
            "2032年4月5日", "2032年4月5日〜9日", "2032年4月5日〜5月1日", "2032年4月5日〜2033年1月2日", "08:50〜09:35"], Shown());
        InEnglish(() => Assert.Equal(["Apr 5, 2032", "Apr 5, 2032", "4月ごろ", "Mon, Apr 5, 2032", "Apr 5", "Mon, Apr 5", "4/5Mon", "Mon", "Sun", "Fri",
            "Apr 5, 2032 at 08:05", "Apr 5, 2032 at 08:05", "Apr 5, 2032", "架空",
            "Apr 5, 2032", "Apr 5, 2032 – Apr 9, 2032", "Apr 5, 2032 – May 1, 2032", "Apr 5, 2032 – Jan 2, 2033", "08:50–09:35"], Shown()));
    }

    [Fact]
    public void ComparedAndSavedValuesDoNotDependOnTheLanguage()
    {
        string[] Values() => [ChangeNormalizer.EffectiveSchoolYear(null, new(2032, 4, 5)).ToString()!, new DateOnly(2032, 4, 5).WithoutWeekday(),
            ChangeParseException.MessageFor(ChangeErrorCode.Date, 3), string.Join(",", UserPreferences.Languages), UserPreferences.LanguageLabel("ja"), UserPreferences.LanguageLabel("en")];
        var expected = Values();
        InEnglish(() => Assert.Equal(expected, Values()));
    }
}
