using System.Diagnostics;
using System.Globalization;
using System.Text;
using Maswadda.Ai.Idrak;
using Maswadda.Application.Ai;
using Maswadda.Application.Databases;
using Maswadda.Application.Models;
using Maswadda.Application.Ports;
using Maswadda.Infrastructure;
using Maswadda.Infrastructure.Configuration;
using Maswadda.Infrastructure.Databases;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.DependencyInjection;
using Xunit;
using Xunit.Abstractions;

namespace Maswadda.Tests.Databases;

/// <summary>
/// 20 questions to a made-up shop, with the query that gives the right rows written down before the first run. An answer is
/// right when it returns the same rows: their order and further columns do not count, the names of the columns neither.
/// Opt-in (MASWADDA_REAL_MODELS_DIR); MASWADDA_REAL_RESULTS names a folder for the results.
/// </summary>
[Trait("Category", "RealModels")]
public sealed class RealModelAskDatabaseTests(ITestOutputHelper output) : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), $"MaswaddaRealAsk_{Guid.NewGuid():N}");
    private readonly TempSqlite _file = new();
    private readonly SqliteDatabase _database = new();

    private const string Shop = """
        DROP VIEW names; DROP TABLE people; DROP TABLE "odd ""name";
        CREATE TABLE customers (id INTEGER PRIMARY KEY, name TEXT NOT NULL, city TEXT, joined_on DATE);
        CREATE TABLE categories (id INTEGER PRIMARY KEY, name TEXT NOT NULL);
        CREATE TABLE products (id INTEGER PRIMARY KEY, name TEXT NOT NULL, category_id INTEGER REFERENCES categories(id), price REAL, stock INTEGER);
        CREATE TABLE orders (id INTEGER PRIMARY KEY, customer_id INTEGER REFERENCES customers(id), ordered_on DATE, status TEXT);
        CREATE TABLE order_items (order_id INTEGER REFERENCES orders(id), product_id INTEGER REFERENCES products(id), quantity INTEGER, unit_price REAL, PRIMARY KEY (order_id, product_id));
        CREATE TABLE employees (id INTEGER PRIMARY KEY, name TEXT NOT NULL, job TEXT, salary REAL, manager_id INTEGER REFERENCES employees(id));
        CREATE TABLE reviews (id INTEGER PRIMARY KEY, product_id INTEGER REFERENCES products(id), customer_id INTEGER REFERENCES customers(id), stars INTEGER, written_on DATE);
        INSERT INTO customers VALUES (1,'Mona','Cairo','2025-01-10'),(2,'Omar','Riyadh','2025-03-02'),(3,'Lina','Cairo','2025-11-20'),(4,'Sami','Dubai','2026-02-14'),(5,'Huda','Riyadh','2026-05-01'),(6,'Karim','Amman','2026-06-30');
        INSERT INTO categories VALUES (1,'Books'),(2,'Toys'),(3,'Kitchen'),(4,'Garden'),(5,'Music');
        INSERT INTO products VALUES (1,'Atlas',1,40,12),(2,'Novel',1,15,0),(3,'Puzzle',2,20,30),(4,'Robot',2,90,4),(5,'Kettle',3,55,7),(6,'Pan',3,35,0),(7,'Mug',3,8,100),(8,'Rake',4,25,9);
        INSERT INTO orders VALUES (1,1,'2026-09-03','paid'),(2,1,'2026-10-11','paid'),(3,2,'2026-10-12','cancelled'),(4,3,'2026-10-20','shipped'),(5,4,'2026-11-02','paid'),(6,2,'2026-11-15','shipped'),(7,1,'2026-11-28','paid'),(8,5,'2025-12-24','paid');
        INSERT INTO order_items VALUES (1,1,1,40),(1,7,4,8),(2,3,2,20),(3,4,1,90),(4,5,1,55),(4,6,1,35),(5,2,3,15),(6,4,1,85),(6,7,2,8),(7,1,2,38),(8,5,1,50);
        INSERT INTO employees VALUES (1,'Nadia','manager',9000,NULL),(2,'Tariq','seller',4000,1),(3,'Rana','seller',4500,1),(4,'Fadi','driver',3000,2);
        INSERT INTO reviews VALUES (1,1,1,5,'2026-09-10'),(2,3,1,4,'2026-10-20'),(3,4,2,2,'2026-11-20'),(4,5,3,3,'2026-10-30'),(5,1,3,4,'2026-11-01'),(6,7,2,1,'2026-11-21');
        """;

    private static readonly (string Question, string Right)[] Questions =
    [
        ("How many customers are there?", "SELECT count(*) FROM customers"),
        ("Which products are out of stock?", "SELECT name FROM products WHERE stock = 0"),
        ("Show the names of the customers in Cairo", "SELECT name FROM customers WHERE city = 'Cairo'"),
        ("What is the most expensive product?", "SELECT name FROM products ORDER BY price DESC LIMIT 1"),
        ("How many products are in each category? Include categories without products.", "SELECT c.name, count(p.id) FROM categories c LEFT JOIN products p ON p.category_id = c.id GROUP BY c.id"),
        ("Which customers have never ordered anything?", "SELECT name FROM customers WHERE id NOT IN (SELECT customer_id FROM orders)"),
        ("How many orders were made in October 2026?", "SELECT count(*) FROM orders WHERE ordered_on LIKE '2026-10%'"),
        ("What is the total value of each order? Give the order id and the total.", "SELECT order_id, sum(quantity * unit_price) FROM order_items GROUP BY order_id"),
        ("Which customer spent the most money in total, not counting orders with the status cancelled?", "SELECT c.name FROM customers c JOIN orders o ON o.customer_id = c.id JOIN order_items i ON i.order_id = o.id WHERE o.status <> 'cancelled' GROUP BY c.id ORDER BY sum(i.quantity * i.unit_price) DESC LIMIT 1"),
        ("List each employee with the name of their manager, only employees who have one", "SELECT e.name, m.name FROM employees e JOIN employees m ON m.id = e.manager_id"),
        ("What is the average number of stars of each product that has reviews?", "SELECT p.name, avg(r.stars) FROM products p JOIN reviews r ON r.product_id = p.id GROUP BY p.id"),
        ("Which products were never ordered? Give their names.", "SELECT name FROM products WHERE id NOT IN (SELECT product_id FROM order_items)"),
        ("كم عدد الطلبات؟", "SELECT count(*) FROM orders"),
        ("اعرض أسماء المنتجات التي سعرها أكبر من 50", "SELECT name FROM products WHERE price > 50"),
        ("ما متوسط رواتب الموظفين الذين وظيفتهم seller؟", "SELECT avg(salary) FROM employees WHERE job = 'seller'"),
        ("كم عدد العملاء في كل مدينة؟", "SELECT city, count(*) FROM customers GROUP BY city"),
        ("ما أسماء العملاء الذين طلبوا المنتج Robot؟", "SELECT DISTINCT c.name FROM customers c JOIN orders o ON o.customer_id = c.id JOIN order_items i ON i.order_id = o.id JOIN products p ON p.id = i.product_id WHERE p.name = 'Robot'"),
        ("ما إجمالي الكمية المباعة من كل منتج تم طلبه؟ اعرض اسم المنتج والكمية", "SELECT p.name, sum(i.quantity) FROM order_items i JOIN products p ON p.id = i.product_id GROUP BY p.id"),
        ("من هم العملاء الذين لم يطلبوا شيئاً في نوفمبر 2026؟", "SELECT name FROM customers WHERE id NOT IN (SELECT customer_id FROM orders WHERE ordered_on LIKE '2026-11%')"),
        ("ما أسماء المنتجات في التصنيف Kitchen مرتبة من الأرخص إلى الأغلى؟", "SELECT p.name FROM products p JOIN categories c ON c.id = p.category_id WHERE c.name = 'Kitchen' ORDER BY p.price")
    ];

    [Fact]
    public async Task TheRightRows_AreWhatTheListSays()
    {
        _file.Execute(Shop);
        var rows = new StringBuilder();
        foreach ((string question, string right) in Questions)
        {
            DatabaseResult result = await RunAsync(right);
            Assert.NotEmpty(result.Rows);
            Assert.True(IsSame(result, result));
            rows.AppendLine(CultureInfo.InvariantCulture, $"{question}\n   {Text(result)}");
        }

        output.WriteLine(rows.ToString());
        Save("ask-right-rows.txt", rows);
        Assert.True(IsSame(await RunAsync("SELECT 1, 2.0 UNION ALL SELECT 3, 4"), await RunAsync("SELECT 'x', 4, 3 UNION ALL SELECT 'y', 2, 1")));
        Assert.False(IsSame(await RunAsync("SELECT 1, 2 UNION ALL SELECT 3, 4"), await RunAsync("SELECT 1, 4 UNION ALL SELECT 3, 2")));
        Assert.False(IsSame(await RunAsync("SELECT 1"), await RunAsync("SELECT 1 UNION ALL SELECT 1")));
    }

    [Theory]
    [InlineData("Qwen3-1.7B")]
    [InlineData("Qwen3-8B")]
    public async Task TwentyQuestions(string modelName)
    {
        if (Environment.GetEnvironmentVariable("MASWADDA_REAL_MODELS_DIR") is not { Length: > 0 } models)
        {
            return;
        }

        _file.Execute(Shop);
        var services = new ServiceCollection();
        services.AddMaswaddaInfrastructure(new MaswaddaStorageOptions { DataDirectory = Path.Combine(_root, "Data") });
        services.AddMaswaddaIdrakAi();
        await using ServiceProvider sp = services.BuildServiceProvider();
        await sp.InitializeMaswaddaStorageAsync();
        await sp.GetRequiredService<ISettingsService>().SaveAsync(AppSettings.Default with { EnableAiFeatures = true, IdrakModelsDirectory = models });
        DiscoveredIdrakModel? model = sp.GetRequiredService<IdrakModelLocator>().Resolve(AiModelSlot.Chat).Candidates.FirstOrDefault(m => m.Path.Contains(modelName, StringComparison.OrdinalIgnoreCase));
        if (model is null)
        {
            output.WriteLine($"{modelName} is not installed.");
            return;
        }

        IReadOnlyList<DatabaseTable> tables = await _database.GetTablesAsync(_file.Connection, null);
        IAskDatabasePort port = sp.GetRequiredService<IAskDatabasePort>();
        var report = new StringBuilder();
        var whole = Stopwatch.StartNew();
        await port.WriteQueryAsync(new AskDatabaseRequest("How many categories are there?", DatabaseKind.Sqlite, tables, model.Path));
        report.AppendLine(CultureInfo.InvariantCulture, $"{model.Path}\nloading and a first query: {whole.Elapsed.TotalSeconds:0.0} s");
        var counts = new Dictionary<string, int> { ["right"] = 0, ["wrong but it ran"] = 0, ["did not run"] = 0, ["refused by the rules"] = 0, ["no query"] = 0 };
        double seconds = 0;
        foreach ((string question, string right) in Questions)
        {
            var watch = Stopwatch.StartNew();
            AiResult<AskDatabaseReply> reply = await port.WriteQueryAsync(new AskDatabaseRequest(question, DatabaseKind.Sqlite, tables, model.Path));
            seconds += watch.Elapsed.TotalSeconds;
            (string what, string? more) = await JudgeAsync(reply, right);
            counts[what]++;
            report.AppendLine(CultureInfo.InvariantCulture, $"\n=== {what}, {watch.Elapsed.TotalSeconds:0.0} s: {question}\n{reply.Value?.Sql ?? reply.Message}\n   {more}");
        }

        report.AppendLine(CultureInfo.InvariantCulture, $"\n{modelName}: {string.Join(", ", counts.Select(c => $"{c.Value} {c.Key}"))}; {seconds / Questions.Length:0.0} s each");
        output.WriteLine(report.ToString());
        Save($"ask-{modelName}.txt", report);
    }

    private async Task<(string What, string? More)> JudgeAsync(AiResult<AskDatabaseReply> reply, string right)
    {
        if (reply.Value is not { } query)
        {
            return ("no query", null);
        }

        if (ReadOnlySql.Check(query.Sql, DatabaseKind.Sqlite).Refusal is { } refusal)
        {
            return ("refused by the rules", refusal);
        }

        try
        {
            DatabaseResult result = await RunAsync(query.Sql);
            return (IsSame(await RunAsync(right), result) ? "right" : "wrong but it ran", Text(result));
        }
        catch (DatabaseException ex)
        {
            return ("did not run", ex.Message);
        }
    }

    private Task<DatabaseResult> RunAsync(string sql) => _database.QueryAsync(_file.Connection, null, sql, new Dictionary<string, string>(), DatabaseLimits.Create(200, 30));

    private static string Text(DatabaseResult result) => string.Join(" | ", result.Rows.Take(12).Select(r => string.Join(", ", r.Select(v => v ?? "NULL"))));

    /// <summary>The right columns are among the returned ones, in any order, with the same rows.</summary>
    private static bool IsSame(DatabaseResult right, DatabaseResult got)
    {
        if (right.Rows.Count != got.Rows.Count)
        {
            return false;
        }

        string[] expected = Sorted(right, [.. Enumerable.Range(0, right.Columns.Count)]);
        return Choices(got.Columns.Count, right.Columns.Count).Any(columns => expected.SequenceEqual(Sorted(got, columns)));
    }

    private static IEnumerable<int[]> Choices(int from, int count) =>
        count == 0 ? [[]] : Choices(from, count - 1).SelectMany(head => Enumerable.Range(0, from).Where(i => !head.Contains(i)).Select(i => (int[])[.. head, i]));

    private static string[] Sorted(DatabaseResult result, int[] columns) => [.. result.Rows.Select(r => string.Join('\u0001', columns.Select(c => Plain(r[c])))).Order(StringComparer.Ordinal)];

    private static string Plain(string? value) =>
        double.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out double number) ? Math.Round(number, 2).ToString(CultureInfo.InvariantCulture) : value ?? "NULL";

    private static void Save(string name, StringBuilder text)
    {
        if (Environment.GetEnvironmentVariable("MASWADDA_REAL_RESULTS") is { Length: > 0 } folder)
        {
            File.WriteAllText(Path.Combine(folder, name), text.ToString());
        }
    }

    public void Dispose()
    {
        SqliteConnection.ClearAllPools();
        _file.Dispose();
        if (Directory.Exists(_root))
        {
            Directory.Delete(_root, recursive: true);
        }
    }
}
