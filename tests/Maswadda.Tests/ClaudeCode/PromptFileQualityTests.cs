using System.Diagnostics;
using Maswadda.Ai.Idrak;
using Maswadda.Ai.Idrak.Search;
using Maswadda.Application.ClaudeCode;
using Xunit;
using Xunit.Abstractions;

namespace Maswadda.Tests.ClaudeCode;

/// <summary>How often the right file of a made-up shop project is offered for a task written as a person writes it.</summary>
[Trait("Category", "ClaudeCode")]
public sealed class PromptFileQualityTests(ITestOutputHelper output) : IDisposable
{
    private static readonly (string Path, string Text)[] Project =
    [
        ("src/Shop/Billing/InvoiceTotalCalculator.cs", "public class InvoiceTotalCalculator\n{\n    public decimal AddTax(decimal amount) => amount * 1.14m;\n    public decimal ApplyDiscount(decimal amount, Coupon coupon) => amount - coupon.Value;\n}"),
        ("src/Shop/Billing/InvoicePdfPrinter.cs", "public class InvoicePdfPrinter\n{\n    // Prints the invoice as a PDF page with the logo in the header.\n    public byte[] Print(Invoice invoice) => PdfPage.Render(invoice);\n}"),
        ("src/Shop/Accounts/LoginService.cs", "public class LoginService\n{\n    public Session SignIn(string email, string password) => Verify(email, password);\n    public void LockAccountAfterFailedAttempts(string email) { }\n}"),
        ("src/Shop/Accounts/PasswordResetMailer.cs", "public class PasswordResetMailer\n{\n    public void SendResetLink(string email) => _smtp.Send(email, ResetLink());\n}"),
        ("src/Shop/Orders/OrderRepository.cs", "public class OrderRepository\n{\n    public IReadOnlyList<Order> FindByCustomer(int customerId) => _db.Orders.Where(o => o.CustomerId == customerId).ToList();\n    public void Save(Order order) => _db.SaveChanges();\n}"),
        ("src/Shop/Orders/ShippingRates.cs", "public class ShippingRates\n{\n    public decimal ForCountry(string country, double weight) => _table[country] * (decimal)weight;\n}"),
        ("src/Shop/Orders/OrderExportCsv.cs", "public class OrderExportCsv\n{\n    public string Export(IEnumerable<Order> orders) => string.Join(',', orders);\n}"),
        ("src/Shop/Stock/StockLevelMonitor.cs", "public class StockLevelMonitor\n{\n    public void WarnWhenLow(Product product) { if (product.Quantity < product.Minimum) Notify(product); }\n}"),
        ("web/app/cart/cart.component.ts", "export class CartComponent {\n  removeItem(id: number) { this.items = this.items.filter(i => i.id !== id); }\n  updateQuantity(id: number, quantity: number) { }\n}"),
        ("web/app/cart/cart.component.html", "<table class=\"cart\"><tr *ngFor=\"let item of items\"><td>{{item.name}}</td><td><button (click)=\"removeItem(item.id)\">Remove</button></td></tr></table>"),
        ("web/app/search/product-search.component.ts", "export class ProductSearchComponent {\n  search(text: string) { return this.http.get('/api/products?query=' + text); }\n  showSuggestions() { }\n}"),
        ("web/app/theme/dark-mode.scss", ".dark { background: #111; color: #eee; .button { border-color: #444; } }"),
        ("web/app/shared/date-format.pipe.ts", "export class DateFormatPipe {\n  transform(value: Date, locale: string) { return value.toLocaleDateString(locale); }\n}"),
        ("db/migrations/004_add_customer_phone.sql", "ALTER TABLE customers ADD COLUMN phone varchar(32);"),
        ("tests/Shop.Tests/InvoiceTotalCalculatorTests.cs", "public class InvoiceTotalCalculatorTests\n{\n    [Fact] public void AddTax_AddsFourteenPercent() { }\n}"),
        ("src/Shop/Common/Clock.cs", "public class Clock\n{\n    public DateTime UtcNow => DateTime.UtcNow;\n}"),
    ];

    private static readonly (string Task, string File)[] English =
    [
        ("The tax on the invoice total is wrong when a coupon discount is used", "InvoiceTotalCalculator.cs"),
        ("Put the company logo in the header of the printed invoice", "InvoicePdfPrinter.cs"),
        ("Lock the account after five failed sign in attempts", "LoginService.cs"),
        ("The reset link mail does not arrive", "PasswordResetMailer.cs"),
        ("Loading the orders of a customer is slow", "OrderRepository.cs"),
        ("Add shipping prices for a new country", "ShippingRates.cs"),
        ("Export orders to CSV with a semicolon", "OrderExportCsv.cs"),
        ("Tell me when a product is running low", "StockLevelMonitor.cs"),
        ("Removing an item from the cart does nothing", "cart.component.ts"),
        ("Product search should show suggestions while typing", "product-search.component.ts"),
        ("Buttons are hard to see in dark mode", "dark-mode.scss"),
        ("Dates are shown in the wrong format", "date-format.pipe.ts"),
        ("Make the customer phone column longer", "004_add_customer_phone.sql"),
        ("People who forgot their credentials cannot get back in", "PasswordResetMailer.cs"), // no shared word
    ];

    private static readonly (string Task, string File)[] ArabicWithCodeWords =
    [
        ("أصلح حساب الضريبة في InvoiceTotalCalculator", "InvoiceTotalCalculator.cs"),
        ("زر الحذف في cart لا يعمل", "cart.component.ts"),
        ("أضف تصدير الطلبات إلى CSV بفاصلة منقوطة", "OrderExportCsv.cs"),
        ("حسّن ألوان dark mode", "dark-mode.scss"),
    ];

    private static readonly (string Task, string File)[] ArabicOnly =
    [
        ("مجموع الفاتورة خطأ بعد الخصم", "InvoiceTotalCalculator.cs"),
        ("رابط استعادة كلمة المرور لا يصل", "PasswordResetMailer.cs"),
        ("أضف أسعار الشحن لدولة جديدة", "ShippingRates.cs"),
    ];

    private readonly string _root = Directory.CreateTempSubdirectory("maswadda-shop").FullName;

    public void Dispose() => Directory.Delete(_root, recursive: true);

    [Fact]
    public async Task TheRightFile_IsUsuallyOffered_ForEnglishTasks_AndForArabicOnesWithCodeWords()
    {
        foreach ((string path, string text) in Project)
        {
            string full = Path.Combine(_root, path);
            Directory.CreateDirectory(Path.GetDirectoryName(full)!);
            File.WriteAllText(full, text);
        }

        Assert.True(await CountAsync("English", English) >= 12);
        Assert.Equal(ArabicWithCodeWords.Length, await CountAsync("Arabic with a code word", ArabicWithCodeWords));
        Assert.Equal(0, await CountAsync("Arabic only", ArabicOnly)); // the dialog says why
    }

    /// <summary>Opt-in: MASWADDA_FILE_SEARCH_ROOT is a real, large project; prints how long the search takes and what it offers.</summary>
    [Fact]
    public async Task OnALargeProject_PrintsTheTime()
    {
        if (Environment.GetEnvironmentVariable("MASWADDA_FILE_SEARCH_ROOT") is not { Length: > 0 } root)
        {
            return;
        }

        var watch = Stopwatch.StartNew();
        ProjectFileMatches found = await Finder().FindAsync(root, Environment.GetEnvironmentVariable("MASWADDA_FILE_SEARCH_TASK") ?? "Fix the window layout");
        output.WriteLine($"{watch.ElapsedMilliseconds} ms, partial: {found.IsPartial}\n{string.Join('\n', found.Files.Select(f => f.RelativePath))}");
    }

    private static ProjectFileFinder Finder() => new(new IdrakRepoFileList(), new IdrakKeywordSearch());

    private async Task<int> CountAsync(string name, (string Task, string File)[] tasks)
    {
        int offered = 0;
        int first = 0;
        var watch = Stopwatch.StartNew();
        foreach ((string task, string file) in tasks)
        {
            ProjectFileMatches found = await Finder().FindAsync(_root, task);
            int place = found.Files.ToList().FindIndex(f => f.RelativePath.EndsWith("/" + file, StringComparison.Ordinal)) + 1;
            offered += place > 0 ? 1 : 0;
            first += place == 1 ? 1 : 0;
            output.WriteLine($"{(place == 0 ? "-" : place)} of {found.Files.Count}: {task}");
        }

        output.WriteLine($"{name}: offered {offered}/{tasks.Length}, first {first}/{tasks.Length}, {watch.ElapsedMilliseconds / tasks.Length} ms each");
        return offered;
    }
}
