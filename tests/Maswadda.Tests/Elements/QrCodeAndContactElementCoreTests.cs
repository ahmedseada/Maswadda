using System.Text;
using Maswadda.Application.Elements;
using Xunit;

namespace Maswadda.Tests.Elements;

[Trait("Category", "Elements")]
public sealed class QrCodeAndContactElementCoreTests
{
    private static readonly byte[] PngSignature = [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A];

    [Fact]
    public void QrCode_RenderProducesSquareMatrixWithFinderPatterns()
    {
        var core = new QrCodeElementCore(new QrCodeElementData { Content = "HELLO", QuietZone = false, ErrorCorrection = QrErrorCorrection.L });

        QrRenderResult result = core.Render();

        Assert.True(result.IsSuccess);
        QrMatrix matrix = result.Matrix!;
        Assert.Equal(21, matrix.Size);
        Assert.True(matrix.IsDark(0, 0));
        Assert.True(matrix.IsDark(0, 6));
        Assert.False(matrix.IsDark(1, 1));
        Assert.True(matrix.IsDark(2, 2));
        Assert.True(matrix.IsDark(0, matrix.Size - 1));
        Assert.True(matrix.IsDark(matrix.Size - 1, 0));
        Assert.Null(result.Png);
    }

    [Fact]
    public void QrCode_QuietZoneAddsFourModulesEachSide()
    {
        var core = new QrCodeElementCore(new QrCodeElementData { Content = "HELLO", ErrorCorrection = QrErrorCorrection.L, QuietZone = true });

        QrMatrix matrix = core.Render().Matrix!;

        Assert.Equal(29, matrix.Size);
        Assert.False(matrix.IsDark(0, 0));
        Assert.True(matrix.IsDark(4, 4));
    }

    [Fact]
    public void QrCode_RenderPngProducesPngOfRoughlyTheChosenSize()
    {
        var core = new QrCodeElementCore(new QrCodeElementData { Content = "https://example.com/maswadda", SizePx = 512 });

        QrRenderResult result = core.RenderPng();

        Assert.True(result.IsSuccess);
        byte[] png = result.Png!;
        Assert.Equal(PngSignature, png.Take(8));
        int width = (png[16] << 24) | (png[17] << 16) | (png[18] << 8) | png[19];
        Assert.InRange(width, 400, 640);
    }

    [Fact]
    public void QrCode_ArabicTextEncodes()
    {
        Assert.True(new QrCodeElementCore(new QrCodeElementData { Content = "مسودة — ملاحظات" }).Render().IsSuccess);
    }

    [Fact]
    public void QrCode_EmptyAndTooLongContentReportReadableErrors()
    {
        QrRenderResult empty = new QrCodeElementCore(new QrCodeElementData { Content = "" }).Render();
        Assert.False(empty.IsSuccess);
        Assert.Contains("Type a link", empty.Error, StringComparison.Ordinal);

        QrRenderResult tooLong = new QrCodeElementCore(new QrCodeElementData { Content = new string('x', 5000), ErrorCorrection = QrErrorCorrection.H }).Render();
        Assert.False(tooLong.IsSuccess);
        Assert.Contains("Too long", tooLong.Error, StringComparison.Ordinal);
    }

    [Fact]
    public void QrCode_SettingsSnapAndRoundTrip()
    {
        QrCodeElementCore core = QrCodeElementCore.FromLink(" https://example.com ", Guid.Parse("11111111-2222-3333-4444-555555555555"));
        core.SizePx = 600;
        core.ErrorCorrection = QrErrorCorrection.Q;
        core.DarkColor = "rgb(10, 20, 30)";
        core.LightColor = "not a colour";
        core.QuietZone = false;

        QrCodeElementCore reloaded = QrCodeElementCore.Load(core.Save());

        Assert.Equal("https://example.com", reloaded.Content);
        Assert.Equal(512, reloaded.SizePx);
        Assert.Equal(QrErrorCorrection.Q, reloaded.ErrorCorrection);
        Assert.Equal(("#0A141E", "#FFFFFF"), (reloaded.DarkColor, reloaded.LightColor));
        Assert.False(reloaded.QuietZone);
        Assert.Equal(Guid.Parse("11111111-2222-3333-4444-555555555555"), reloaded.SourceItemId);
        Assert.True(reloaded.IsUrl);
        Assert.Contains("\"errorCorrection\":\"Q\"", core.Save(), StringComparison.Ordinal);
    }

    [Fact]
    public void QrCode_LowContrastColoursAreFlagged()
    {
        var core = new QrCodeElementCore(new QrCodeElementData { Content = "x", DarkColor = "#BBBBBB", LightColor = "#FFFFFF" });
        Assert.True(core.HasLowContrast);
        core.DarkColor = "#000000";
        Assert.False(core.HasLowContrast);
    }

    [Fact]
    public void QrCode_FormattersAndFileName()
    {
        QrCodeElementCore url = QrCodeElementCore.FromLink("https://example.com/a b");
        Assert.Equal("https://example.com/a b", url.ToPlainText());
        Assert.Equal("## Site\n\nQR code for [https://example.com/a b](https://example.com/a%20b)", url.ToMarkdown("Site"));

        var text = new QrCodeElementCore(new QrCodeElementData { Content = "WIFI:T:WPA;S:Home;P:secret;;" });
        Assert.False(text.IsUrl);
        Assert.Equal("QR code text:\n\n> WIFI:T:WPA;S:Home;P:secret;;", text.ToMarkdown(""));
        Assert.Equal("Wi_Fi_ code.png", text.SuggestedFileName("Wi/Fi? code"));
        Assert.Equal("qr-code.png", text.SuggestedFileName(null));
    }

    [Fact]
    public void QrCode_LoadPlainTextBecomesContent()
    {
        Assert.Equal("hello there", QrCodeElementCore.Load("hello there").Content);
        Assert.Equal("https://example.com", QrCodeElementCore.Load(null).Content);
    }

    [Theory]
    [InlineData("Ahmed Seada", "", "AS")]
    [InlineData("  ahmed  ", "", "A")]
    [InlineData("Mary Ann van Dyke", "", "MD")]
    [InlineData("أحمد سعادة", "", "أس")]
    [InlineData("(Bob) Smith", "", "BS")]
    [InlineData("", "zed@example.com", "Z")]
    [InlineData("", "", "?")]
    public void Contact_Initials(string name, string email, string expected)
    {
        Assert.Equal(expected, ContactElementCore.GetInitials(name, email));
    }

    [Fact]
    public void Contact_LinksForEmailPhoneAndWebsite()
    {
        var core = new ContactElementCore(new ContactElementData
        {
            Name = "Ahmed Seada",
            Phone = "+20 (100) 123-4567",
            Email = "ahmed@example.com",
            Website = "example.com/about"
        });

        Assert.Equal("mailto:ahmed@example.com", core.EmailUri!.OriginalString);
        Assert.Equal("tel:+201001234567", core.PhoneUri!.OriginalString);
        Assert.Equal("https://example.com/about", core.WebsiteUri!.AbsoluteUri);
    }

    [Theory]
    [InlineData("javascript:alert(1)")]
    [InlineData("file:///C:/Windows")]
    [InlineData("   ")]
    public void Contact_WebsiteRejectsNonHttpSchemes(string website)
    {
        Assert.Null(new ContactElementCore(new ContactElementData { Website = website }).WebsiteUri);
    }

    [Theory]
    [InlineData("a@b.co", true)]
    [InlineData("first.last+tag@sub.example.org", true)]
    [InlineData("no-at-sign", false)]
    [InlineData("two@@example.com", false)]
    [InlineData("a@b", false)]
    [InlineData("a b@example.com", false)]
    [InlineData("a@example.com?subject=x", false)]
    public void Contact_EmailPlausibility(string email, bool expected)
    {
        Assert.Equal(expected, ContactElementCore.IsPlausibleEmail(email));
    }

    [Fact]
    public void Contact_PhoneWithoutDigitsHasNoLinkAndArabicDigitsAreConverted()
    {
        Assert.Null(new ContactElementCore(new ContactElementData { Phone = "ask reception" }).PhoneUri);
        Assert.Equal("+2010", ContactElementCore.NormalizePhone("+٢٠١٠"));
    }

    [Fact]
    public void Contact_AvatarColourIsStableAndReadable()
    {
        var a = new ContactElementCore(new ContactElementData { Name = "Ahmed Seada" });
        var b = new ContactElementCore(new ContactElementData { Name = "ahmed seada " });

        Assert.Equal(a.AvatarColor, b.AvatarColor);
        Assert.Matches("^#[0-9A-F]{6}$", a.AvatarColor);
        Assert.Contains(a.AvatarForeground, new[] { "#000000", "#FFFFFF" });
    }

    [Fact]
    public void Contact_VCardIsVersion3WithEscapingAndCrLf()
    {
        var core = new ContactElementCore(new ContactElementData
        {
            Name = "Ahmed Seada",
            Role = "Lead, Platform",
            Company = "Acme; Inc",
            Phone = "+20 100 123 4567",
            Email = "ahmed@example.com",
            Website = "example.com",
            Notes = "Met at conf\nLikes C#\\.NET"
        });

        string vcard = core.ToVCard();

        Assert.Equal(
            "BEGIN:VCARD\r\nVERSION:3.0\r\nN:Seada;Ahmed;;;\r\nFN:Ahmed Seada\r\nORG:Acme\\; Inc\r\nTITLE:Lead\\, Platform\r\n" +
            "TEL;TYPE=VOICE:+20 100 123 4567\r\nEMAIL;TYPE=INTERNET:ahmed@example.com\r\nURL:https://example.com/\r\n" +
            "NOTE:Met at conf\\nLikes C#\\\\.NET\r\nEND:VCARD\r\n",
            vcard);
    }

    [Fact]
    public void Contact_VCardFoldsLongLinesAtSeventyFiveOctetsWithoutSplittingCharacters()
    {
        var core = new ContactElementCore(new ContactElementData { Name = "Test", Notes = string.Concat(Enumerable.Repeat("ملاحظة طويلة جدا ", 12)) });

        string vcard = core.ToVCard();
        string[] physicalLines = vcard.Split("\r\n", StringSplitOptions.RemoveEmptyEntries);

        Assert.All(physicalLines, line => Assert.True(Encoding.UTF8.GetByteCount(line) <= 75, line));
        string unfolded = vcard.Replace("\r\n ", string.Empty, StringComparison.Ordinal);
        Assert.Contains("NOTE:" + core.Notes.Trim(), unfolded, StringComparison.Ordinal);
        Assert.DoesNotContain('\uFFFD', vcard);
    }

    [Fact]
    public void Contact_VCardForEmptyNameFallsBackToCompany()
    {
        string vcard = new ContactElementCore(new ContactElementData { Company = "Acme" }).ToVCard();

        Assert.Contains("\r\nN:;;;;\r\n", vcard, StringComparison.Ordinal);
        Assert.Contains("\r\nFN:Acme\r\n", vcard, StringComparison.Ordinal);
    }

    [Fact]
    public void Contact_SerializationRoundTripAndFileName()
    {
        var core = new ContactElementCore();
        core.Name = " Ahmed \n Seada ";
        core.Role = "Engineer";
        core.Company = "Maswadda";
        core.Phone = "123";
        core.Email = "a@b.co";
        core.Website = "https://maswadda.app";
        core.Notes = "  multi\nline  ";

        ContactElementCore reloaded = ContactElementCore.Load(core.Save());

        Assert.Equal(("Ahmed Seada", "Engineer", "Maswadda", "123", "a@b.co", "https://maswadda.app", "multi\nline"),
            (reloaded.Name, reloaded.Role, reloaded.Company, reloaded.Phone, reloaded.Email, reloaded.Website, reloaded.Notes));
        Assert.Equal("Ahmed Seada.vcf", reloaded.SuggestedFileName());
        Assert.Equal("legacy notes", ContactElementCore.Load("legacy notes").Notes);
    }

    [Fact]
    public void Contact_Formatters()
    {
        var core = new ContactElementCore(new ContactElementData
        {
            Name = "Ahmed Seada",
            Role = "Engineer",
            Company = "Maswadda",
            Phone = "+20 100",
            Email = "a@b.co",
            Website = "maswadda.app",
            Notes = "- not a list"
        });

        Assert.Equal(
            "Ahmed Seada\nEngineer, Maswadda\nPhone: +20 100\nEmail: a@b.co\nWebsite: maswadda.app\n\n- not a list",
            core.ToPlainText());
        Assert.Equal(
            "## Contact\n\n**Ahmed Seada** — Engineer, Maswadda\n\n" +
            "- Phone: [+20 100](tel:+20100)\n- Email: [a@b.co](mailto:a@b.co)\n- Website: [maswadda.app](https://maswadda.app/)\n\n" +
            "> \\- not a list",
            core.ToMarkdown("Contact"));
    }
}
