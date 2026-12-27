using System.Globalization;
using Maswadda.Application.Proposals;
using Xunit;

namespace Maswadda.Tests.Proposals;

/// <summary>The plain date rules, seen from Thursday 24 December 2026, 10:00.</summary>
[Trait("Category", "Ai")]
public sealed class DateWordsTests
{
    private static readonly DateTime Now = new(2026, 12, 24, 10, 0, 0);

    /// <summary>For a reminder and an appointment: "date time repeat", or null when it must be asked.</summary>
    [Theory]
    [InlineData("tomorrow at 5", "2026-12-25 17:00")]
    [InlineData("غدًا الساعة 5", "2026-12-25 17:00")]
    [InlineData("in 20 minutes", "2026-12-24 10:20")]
    [InlineData("in an hour", "2026-12-24 11:00")]
    [InlineData("in half an hour", "2026-12-24 10:30")]
    [InlineData("بعد ساعتين", "2026-12-24 12:00")]
    [InlineData("بعد ساعة ونصف", "2026-12-24 11:30")]
    [InlineData("بعد ربع ساعة", "2026-12-24 10:15")]
    [InlineData("بعد ٤٥ دقيقة", "2026-12-24 10:45")]
    [InlineData("at 5", "2026-12-24 17:00")]
    [InlineData("at 8", "2026-12-24 20:00")] // the next 8 on the clock
    [InlineData("at 8 am", "2026-12-25 08:00")]
    [InlineData("today at 8 am", "2026-12-24 08:00")] // over: the caller says so
    [InlineData("08:00", "2026-12-25 08:00")]
    [InlineData("2026-12-28 09:00", "2026-12-28 09:00")]
    [InlineData("tomorrow 05:30", "2026-12-25 05:30")]
    [InlineData("tomorrow 05:30 pm", "2026-12-25 17:30")]
    [InlineData("tomorrow at noon", "2026-12-25 12:00")]
    [InlineData("half past two on Friday", "2026-12-25 14:30")]
    [InlineData("quarter to 9 tomorrow", "2026-12-25 08:45")]
    [InlineData("يوم الجمعة الساعة الخامسة والنصف", "2026-12-25 17:30")]
    [InlineData("بكرة الساعة 9 إلا ربع الصبح", "2026-12-25 08:45")]
    [InlineData("بكرة الساعة تمانية ونص الصبح", "2026-12-25 08:30")]
    [InlineData("الأحد الساعة الثانية عشرة ظهرا", "2026-12-27 12:00")]
    [InlineData("the 5th at 10", "2027-01-05 10:00")]
    [InlineData("5th of May", "2027-05-05")]
    [InlineData("tomorrow", "2026-12-25")]
    [InlineData("every day at 8", "2026-12-25 08:00 Daily")]
    [InlineData("every morning at 7", "2026-12-25 07:00 Daily")]
    [InlineData("كل يوم الساعة 9 مساء", "2026-12-24 21:00 Daily")]
    [InlineData("every Monday at 9", "2026-12-28 09:00 Weekly")]
    [InlineData("كل خميس الساعة 6", "2026-12-31 18:00 Weekly")]
    [InlineData("كل يوم جمعة الساعة 11", "2026-12-25 11:00 Weekly")]
    [InlineData("every weekday at 9", "2026-12-25 09:00 Weekdays")]
    [InlineData("on the 1st of every month at 10", "2027-01-01 10:00 Monthly")]
    [InlineData("يوم 5 من كل شهر الساعة 10", "2027-01-05 10:00 Monthly")]
    [InlineData("tomorrow evening", null)] // no hour
    [InlineData("8 tonight", null)]
    [InlineData("before Friday", null)]
    [InlineData("the second Tuesday of March", null)]
    [InlineData("every other week on Monday", null)]
    [InlineData("every 3 days", null)]
    [InlineData("every week", null)]
    [InlineData("tomorrow at 25", null)]
    [InlineData("from 3 to 5 tomorrow", null)]
    [InlineData("next week", null)]
    [InlineData("قبل الجمعة", null)]
    [InlineData("later", null)]
    [InlineData(null, null)]
    public void WhenToRemind_IsReadExactly_OrNotAtAll(string? words, string? expected)
    {
        ReadMoment? read = DateWords.ReadWhen(words, Now);

        Assert.Equal(expected, read is { } r
            ? r.Value.ToString(r.HasTime ? "yyyy-MM-dd HH:mm" : "yyyy-MM-dd", CultureInfo.InvariantCulture) + (r.Repeat == Maswadda.Application.Elements.ReminderRepeat.None ? "" : $" {r.Repeat}") : null);
    }

    [Theory]
    [InlineData("today", "2026-12-24")]
    [InlineData("Tomorrow", "2026-12-25")]
    [InlineData("the day after tomorrow", "2026-12-26")]
    [InlineData("Friday", "2026-12-25")]
    [InlineData("by Thursday", "2026-12-31")]
    [InlineData("next Sunday", "2026-12-27")]
    [InlineData("Sunday at 5", "2026-12-27 17:00")]
    [InlineData("Monday 9:30", "2026-12-28 09:30")]
    [InlineData("Monday at 5:30 p.m.", "2026-12-28 17:30")]
    [InlineData("tomorrow morning at 6", "2026-12-25 06:00")]
    [InlineData("8 tonight", "2026-12-24")]
    [InlineData("tonight at 8", "2026-12-24 20:00")]
    [InlineData("in 3 days", "2026-12-27")]
    [InlineData("in a week", "2026-12-31")]
    [InlineData("two weeks from now", "2027-01-07")]
    [InlineData("end of the month", "2026-12-31")]
    [InlineData("12 March", "2027-03-12")]
    [InlineData("by 5 May", "2027-05-05")]
    [InlineData("March 12th, 2027", "2027-03-12")]
    [InlineData("Thursday, 31 December", "2026-12-31")]
    [InlineData("2027-01-15", "2027-01-15")]
    [InlineData("25/12", "2026-12-25")]
    [InlineData("12/25/2026", "2026-12-25")]
    [InlineData("اليوم", "2026-12-24")]
    [InlineData("غدًا", "2026-12-25")]
    [InlineData("بكرة الصبح الساعة 9", "2026-12-25 09:00")]
    [InlineData("بعد غد", "2026-12-26")]
    [InlineData("الخميس القادم", "2026-12-31")]
    [InlineData("يوم الأحد الساعة ٥", "2026-12-27 17:00")]
    [InlineData("الاثنين الساعة 3 بعد الظهر", "2026-12-28 15:00")]
    [InlineData("للثلاثاء", "2026-12-29")]
    [InlineData("بعد ثلاثة أيام", "2026-12-27")]
    [InlineData("بعد أسبوعين", "2027-01-07")]
    [InlineData("بعد أسبوع", "2026-12-31")]
    [InlineData("نهاية الشهر", "2026-12-31")]
    [InlineData("١٢ مارس", "2027-03-12")]
    [InlineData("5 كانون الثاني 2027", "2027-01-05")]
    [InlineData("3/4/2027", null)]
    [InlineData("٣/٤/٢٠٢٧ م", "2027-04-03")] // Arabic writes the day first
    [InlineData("next week", null)]
    [InlineData("الأسبوع القادم", null)]
    [InlineData("last Thursday", null)]
    [InlineData("الخميس الماضي", null)]
    [InlineData("Monday or Tuesday", null)]
    [InlineData("Monday, Tuesday", null)]
    [InlineData("Friday 31 December", null)] // a Thursday
    [InlineData("31 February", null)]
    [InlineData("soon", null)]
    [InlineData("5pm", null)]
    [InlineData("after the holiday", null)]
    [InlineData("بعد العيد", null)]
    [InlineData("", null)]
    public void Words_BecomeADate_OnlyWhenTheyAreClear(string words, string? expected)
    {
        ReadDate? read = DateWords.Read(words, Now);

        Assert.Equal(expected, read is { } r ? r.Value.ToString(r.HasTime ? "yyyy-MM-dd HH:mm" : "yyyy-MM-dd", CultureInfo.InvariantCulture) : null);
    }

    [Theory]
    [InlineData("Omar sends it by Thursday.", "omar", true)]
    [InlineData("Omar sends it by Thursday.", "Thursday", true)]
    [InlineData("Omar sends it by Thursday.", "Om", false)]
    [InlineData("Omar sends it by Thursday.", "Sara", false)]
    [InlineData("اتصل بسارة، ولأحمد التقرير", "سارة", true)]
    [InlineData("اتصل بسارة، ولأحمد التقرير", "احمد", true)]
    [InlineData("اتصل بسارة، ولأحمد التقرير", "حمد", false)]
    [InlineData("anything", "", false)]
    public void ANameOrDate_MustBeInTheNote(string note, string phrase, bool there) => Assert.Equal(there, new NoteWords(note).Has(phrase));

    [Theory]
    [InlineData("Call Sara 0100 123-4567 Sunday", "01001234567", true)]
    [InlineData("اتصل بسارة ٠١٠٠١٢٣٤٥٦٧", "0100 123 4567", true)]
    [InlineData("Call Sara 0100 123-4567 Sunday", "01001234568", false)]
    [InlineData("Room 12 Sara 345", "12345", false)]
    [InlineData("Call Sara", "", false)]
    public void APhoneNumber_MustBeInTheNote(string note, string number, bool there) => Assert.Equal(there, new NoteWords(note).HasNumber(number));
}
