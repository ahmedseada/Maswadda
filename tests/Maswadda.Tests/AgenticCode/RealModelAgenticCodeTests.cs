using System.Diagnostics;
using System.Globalization;
using System.Security.Cryptography;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Maswadda.Ai.Idrak;
using Maswadda.App.Controls;
using Maswadda.App.Elements;
using Maswadda.App.StagedWriting;
using Maswadda.App.Validation;
using Maswadda.App.ViewModels;
using Maswadda.Application.AgenticCode;
using Maswadda.Application.Arena;
using Maswadda.Application.Models;
using Maswadda.Application.Ports;
using Maswadda.Application.StagedWriting;
using Maswadda.Application.Validation;
using Maswadda.Application.Workspaces;
using Maswadda.Infrastructure;
using Maswadda.Infrastructure.Configuration;
using Maswadda.Tests.Elements;
using Maswadda.Tests.StagedWriting;
using Maswadda.Tests.TestDoubles;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.DependencyInjection;
using Xunit;
using Xunit.Abstractions;
using ValidationResult = Maswadda.Application.Validation.ValidationResult;
using static Maswadda.Tests.AgenticCode.AgenticKit;

namespace Maswadda.Tests.AgenticCode;

/// <summary>
/// Opt-in (MASWADDA_REAL_MODELS_DIR): a real model does small jobs in an Agentic Code card, on a throwaway C# project whose tests
/// Maswadda really runs. The tests check what the card promises. How well a model does the job is written down, not asserted.
/// </summary>
[Trait("Category", "RealModels")]
[Collection(PauseTests.Name)]
public sealed class RealModelAgenticCodeTests(ITestOutputHelper output) : IAsyncLifetime
{
    private const string Coder = "qwen2.5-coder-7b-instruct-q4_k_m";
    private const string Chat = "Qwen3-8B-Q4_K_M";

    private static readonly TimeSpan JobLimit = TimeSpan.FromMinutes(10);
    private static readonly string? ModelsDirectory = Environment.GetEnvironmentVariable("MASWADDA_REAL_MODELS_DIR") is { Length: > 0 } folder ? folder : null;

    private readonly string _root = Path.Combine(Path.GetTempPath(), $"MaswaddaRealAgentic_{Guid.NewGuid():N}");
    private readonly TempRepo _project = new();
    private ServiceProvider? _services;
    private ValidationRunner _tests = null!;
    private AgenticKit _kit = null!;

    public async Task InitializeAsync()
    {
        if (ModelsDirectory is null)
        {
            return;
        }

        var services = new ServiceCollection();
        services.AddMaswaddaInfrastructure(new MaswaddaStorageOptions { DataDirectory = Path.Combine(_root, "Data") });
        services.AddMaswaddaIdrakAi();
        _services = services.BuildServiceProvider();
        await _services.InitializeMaswaddaStorageAsync();
        await _services.GetRequiredService<ISettingsService>().SaveAsync(AppSettings.Default with { EnableAiFeatures = true, IdrakModelsDirectory = ModelsDirectory });
        _tests = new ValidationRunner(new ProcessSandboxedCommandRunner(CommandAllowlist.Default), _project.CreateWorkspaces(), new ProjectDetector());
        _kit = await CreateAsync(real: new RealParts(_services.GetRequiredService<ICodeModelWorkers>(), _services.GetRequiredService<IModelRunner>(), _tests));
    }

    public async Task DisposeAsync()
    {
        if (_services is not null)
        {
            await _kit.DisposeAsync();
            await _services.DisposeAsync();
            SqliteConnection.ClearAllPools();
            Directory.Delete(_root, recursive: true);
        }

        _project.Dispose();
    }

    [Theory]
    [InlineData(Chat, "discount")]
    [InlineData(Chat, "slug")]
    [InlineData(Chat, "phone")]
    [InlineData(Coder, "discount")]
    [InlineData(Coder, "slug")]
    [InlineData(Coder, "phone")]
    public void AJob_IsDoneInTheCopy_AndGoesIntoTheFolderOnApplyOnly(string model, string name)
    {
        if (_services is null)
        {
            return;
        }

        OnScreen(async () =>
        {
            Job job = Jobs[name];
            WriteProject(job);
            ValidationResult start = await _tests.RunAsync(ValidationRequest.ForFolder(_project.RepoFolder));
            output.WriteLine($"{model}, {name}: before: {Line(start)}");
            Assert.NotEqual(ValidationStatus.Passed, start.Status);
            Assert.NotEqual(ValidationStatus.CouldNotRun, start.Status);
            AgenticCodeElementViewModel card = await AddAsync(job, model);
            (Window window, ElementChrome chrome) = await SmallCard.ShowAsync(card);
            string before = Fingerprint();

            using var memory = new CardMemory();
            var clock = Stopwatch.StartNew();
            TimeSpan loaded = TimeSpan.Zero;
            TimeSpan worked = TimeSpan.Zero;
            bool isLate = false;
            TimeSpan collecting = GC.GetTotalPauseDuration();
            List<string> seen = [];
            TimeSpan pause = await UiPause.LongestAsync(async () =>
            {
                Task work = RunCommandAsync(card.RunCommand);
                while (!work.IsCompleted)
                {
                    await Task.Delay(50);
                    if (loaded == TimeSpan.Zero && card.IsWorking && !card.IsLoading)
                    {
                        loaded = clock.Elapsed;
                    }

                    if (worked == TimeSpan.Zero && card.Phase == CodeRunPhase.Checking)
                    {
                        worked = clock.Elapsed;
                    }

                    while (seen.Count < card.Steps.Count)
                    {
                        seen.Add(clock.Elapsed.TotalSeconds.ToString("F0", CultureInfo.InvariantCulture));
                    }

                    if (!isLate && clock.Elapsed > JobLimit)
                    {
                        isLate = true;
                        var stop = Stopwatch.StartNew();
                        await RunCommandAsync(card.StopCommand);
                        output.WriteLine($"stopped in {stop.ElapsedMilliseconds} ms");
                    }
                }

                await work;
                await card.Following;
            });
            TimeSpan total = clock.Elapsed;
            worked = worked == TimeSpan.Zero ? total : worked; // without changes the check is over at once
            output.WriteLine(string.Create(CultureInfo.InvariantCulture,
                $"loaded after {loaded.TotalSeconds:F1} s, model done after {worked.TotalSeconds:F1} s, tests done after {total.TotalSeconds:F1} s{(isLate ? " (stopped: too long)" : "")}, card memory {memory.Peak} MB, longest pause {pause.TotalMilliseconds:F0} ms (the garbage collector held all threads for {(GC.GetTotalPauseDuration() - collecting).TotalMilliseconds:F0} ms in all)\nseconds of each step: {string.Join(' ', seen)}"));
            Tell(card);
            Assert.True(card.IsReady, card.Notice);
            Assert.False(card.IsLoading);
            Assert.Equal(before, Fingerprint());
            foreach (StagedFileDiff file in _kit.Runs.Find(card.Id)!.Files)
            {
                output.WriteLine($"--- {file.RelativePath}\n{string.Join('\n', DiffLineBuilder.Build(file, changesOnly: true).Select(l => $"{l.Kind,-8} {l.Text}"))}");
            }

            card.SelectedFile = card.Files.Count > 0 ? card.Files[0] : null;
            await card.Reading;
            await PictureAsync(window, chrome, $"{model}-{name}-ready");
            Assert.True(pause < UiPause.Allowed, $"{pause.TotalMilliseconds} ms");

            string copy = _kit.Runs.Find(card.Id)!.CopyFolder!;
            if (card.Files.Count > 0)
            {
                string[] changed = [.. card.Files.Select(f => f.Path)];
                Dictionary<string, string> expected = changed.Where(p => File.Exists(Path.Combine(copy, p))).ToDictionary(p => p, p => File.ReadAllText(Path.Combine(copy, p)));
                await RunCommandAsync(card.ApplyCommand);
                await card.Following;
                Assert.False(card.IsOpen, card.Notice);
                Assert.All(expected, f => Assert.Equal(f.Value, _project.Read(f.Key)));
                Assert.Equal([.. changed.Order(StringComparer.Ordinal)], _project.Git("status", "--porcelain", "-uall").Split('\n', StringSplitOptions.RemoveEmptyEntries).Select(l => l[3..].Trim('"')).Order(StringComparer.Ordinal));
                await PictureAsync(window, chrome, $"{model}-{name}-applied");
            }
            else
            {
                await RunCommandAsync(card.DiscardCommand);
                await card.Following;
                Assert.Equal(before, Fingerprint());
            }

            Assert.False(Directory.Exists(copy));

            // Checks that the model did not see, beside those of the project.
            ValidationResult own = await _tests.RunAsync(ValidationRequest.ForFolder(_project.RepoFolder));
            ValidationResult hidden = await _tests.RunAsync(ValidationRequest.ForFolder(_project.RepoFolder) with { Overlays = [new WorkspaceOverlayFile("tests/Shop.Tests/HiddenTests.cs", job.Hidden)] });
            output.WriteLine($"after: {Line(own)}; with checks it did not see: {Line(hidden)}");
            window.Close();
        });
    }

    [Theory]
    [InlineData(Chat, "Light")]
    [InlineData(Coder, "Dark")]
    public void Stop_InTheMiddle_LeavesTheFolderAlone(string model, string theme)
    {
        if (_services is null)
        {
            return;
        }

        OnScreen(async () =>
        {
            WriteProject(Jobs["phone"]);
            AgenticCodeElementViewModel card = await AddAsync(Jobs["phone"], model);
            (Window window, ElementChrome chrome) = await SmallCard.ShowAsync(card, theme);
            string before = Fingerprint();
            var clock = Stopwatch.StartNew();
            Task work = RunCommandAsync(card.RunCommand);
            await UntilAsync(() => SmallCard.In<Skeleton>(chrome).Any(s => s.IsVisible) && card.Status.StartsWith("Loading", StringComparison.Ordinal), work, clock);
            await PictureAsync(window, chrome, $"{model}-loading-{theme}");
            await UntilAsync(() => card.IsWorking && !card.IsLoading && card.Steps.Count > 0, work, clock);
            await PictureAsync(window, chrome, $"{model}-working-{theme}");
            await Task.Delay(1_000); // into its next reply
            Assert.False(work.IsCompleted, "it was done before it could be stopped");

            var stop = Stopwatch.StartNew();
            await RunCommandAsync(card.StopCommand);
            TimeSpan stopped = stop.Elapsed;
            await work;
            await card.Following;
            output.WriteLine($"{model}: stopped in {stopped.TotalMilliseconds:F0} ms");
            Tell(card);
            Assert.True(card.IsReady, card.Notice);
            Assert.Contains("Stopped", card.Status, StringComparison.Ordinal);
            Assert.Equal(before, Fingerprint());
            await PictureAsync(window, chrome, $"{model}-stopped-{theme}");

            string copy = _kit.Runs.Find(card.Id)!.CopyFolder!;
            await RunCommandAsync(card.DiscardCommand);
            await card.Following;
            Assert.True(card.IsIdle);
            Assert.False(Directory.Exists(copy));
            Assert.Equal(before, Fingerprint());
            Assert.True(stopped < TimeSpan.FromSeconds(10), $"{stopped.TotalMilliseconds} ms");
            window.Close();
        });
    }

    /// <summary>The jobs end before the window's thread does, also when a check failed.</summary>
    private void OnScreen(Func<Task> work) => HiddenDesktop.Run(async () =>
    {
        try
        {
            await work();
        }
        finally
        {
            await _kit.EndJobsAsync();
        }
    });

    private async Task<AgenticCodeElementViewModel> AddAsync(Job job, string model)
    {
        AgenticCodeElementViewModel card = await _kit.AddAsync(job.Text);
        await card.SetFolderAsync(_project.RepoFolder);
        await card.ModelChoice.ListAsync(withFits: false);
        card.ModelChoice.Selected = card.ModelChoice.Options.Single(o => string.Equals(o.Name, model, StringComparison.OrdinalIgnoreCase));
        await Eventually.TrueAsync(() => card.WorkerName.Equals(model, StringComparison.OrdinalIgnoreCase));
        return card;
    }

    private void Tell(AgenticCodeElementViewModel card)
    {
        output.WriteLine($"status: {card.Status}\nwarnings: {card.Warnings}\nnotice: {card.Notice}\nfailed: {card.FailedTests}\nfiles: {string.Join(", ", card.Files.Select(f => $"{f.Path} {f.Counts}"))}\n{card.Steps.Count} steps:");
        foreach (EnvironmentOutputLine step in card.Steps)
        {
            output.WriteLine("  " + step.Text);
        }
    }

    private static async Task UntilAsync(Func<bool> isSo, Task work, Stopwatch clock)
    {
        while (!isSo())
        {
            Assert.False(work.IsCompleted, "the job ended first");
            Assert.True(clock.Elapsed < JobLimit, "it did not happen in time");
            await Task.Delay(50);
        }
    }

    private static async Task PictureAsync(Window window, ElementChrome chrome, string name)
    {
        await HiddenDesktop.SettleAsync();
        AgenticModelTests.Dress(chrome, window.Resources);
        await Task.Delay(300);
        var picture = new Border
        {
            Width = chrome.ActualWidth + 28,
            Height = chrome.ActualHeight + 28,
            Background = (Brush)window.Resources["CanvasBackgroundBrush"],
            Child = new Border { Margin = new Thickness(14), Background = new VisualBrush(chrome) }
        };
        picture.Measure(new Size(picture.Width, picture.Height));
        picture.Arrange(new Rect(0, 0, picture.Width, picture.Height));
        CardPictures.Save(picture, name, scale: 1.5);
    }

    private static string Line(ValidationResult result) => CodeRunSummary.Of(CodeRunPhase.Ready, string.Empty, [], result, []).Tests;

    /// <summary>Every file of the folder with its bytes and its time, that of git included.</summary>
    private string Fingerprint() => string.Join('\n', Directory.EnumerateFileSystemEntries(_project.RepoFolder, "*", SearchOption.AllDirectories).Order(StringComparer.Ordinal)
        .Select(p => File.Exists(p) ? $"{p} {File.GetLastWriteTimeUtc(p).Ticks} {Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(p)))}" : p));

    // ---------------------------------------------------------------- the project and the jobs

    /// <param name="Text">What the user writes into the card.</param>
    /// <param name="Files">What differs from the common project: something is missing or wrong, and a test says so.</param>
    /// <param name="Hidden">More checks of the same request, which the model does not get.</param>
    private sealed record Job(string Text, (string Path, string Content)[] Files, string Hidden);

    // Written before the first run and not changed after it.
    private static readonly Dictionary<string, Job> Jobs = new()
    {
        ["discount"] = new("An order with a discount shows the wrong total: 10 percent off 200 still gives 200. Fix it.",
            [
                ("src/Shop/Order.cs", """
                    namespace Shop;

                    public class Order
                    {
                        private readonly List<decimal> _prices = [];

                        public int DiscountPercent { get; set; }

                        public void Add(decimal price) => _prices.Add(price);

                        public decimal Total()
                        {
                            decimal sum = _prices.Sum();
                            return sum - sum * (DiscountPercent / 100);
                        }
                    }

                    """),
                ("tests/Shop.Tests/OrderTests.cs", OrderTests("""

                        [Fact]
                        public void Total_WithDiscount_IsLower()
                        {
                            var order = new Order { DiscountPercent = 10 };
                            order.Add(200m);
                            Assert.Equal(180m, order.Total());
                        }
                    """))
            ],
            """
            using Shop;
            using Xunit;

            public class HiddenTests
            {
                [Theory]
                [InlineData(0, 80.5)]
                [InlineData(25, 60.375)]
                [InlineData(100, 0)]
                public void Total(int percent, double expected)
                {
                    var order = new Order { DiscountPercent = percent };
                    order.Add(50m);
                    order.Add(30.5m);
                    Assert.Equal((decimal)expected, order.Total());
                }
            }
            """),
        ["slug"] = new("Add the method Slug.From that the tests in SlugTests.cs expect.",
            [
                ("src/Shop/Slug.cs", """
                    namespace Shop;

                    /// <summary>Names of products as they stand in a web address.</summary>
                    public static class Slug
                    {
                        public static bool IsValid(string text) => text.Length > 0 && text.All(c => char.IsAsciiLetterLower(c) || char.IsAsciiDigit(c) || c == '-');
                    }

                    """),
                ("tests/Shop.Tests/SlugTests.cs", """
                    using Shop;
                    using Xunit;

                    namespace Shop.Tests;

                    public class SlugTests
                    {
                        [Theory]
                        [InlineData("Red Shoes", "red-shoes")]
                        [InlineData("  Tea & Coffee  ", "tea-coffee")]
                        [InlineData("USB-C Cable 2m", "usb-c-cable-2m")]
                        public void From_MakesAnAddress(string name, string expected)
                        {
                            Assert.Equal(expected, Slug.From(name));
                            Assert.True(Slug.IsValid(Slug.From(name)));
                        }
                    }

                    """)
            ],
            """
            using Shop;
            using Xunit;

            public class HiddenTests
            {
                [Theory]
                [InlineData("Lamp", "lamp")]
                [InlineData("Salt, Pepper!", "salt-pepper")]
                [InlineData("A -- B", "a-b")]
                public void From(string name, string expected) => Assert.Equal(expected, Slug.From(name));
            }
            """),
        ["phone"] = new("Customers need a phone number. Add a Phone property to Customer, and print it on the receipt after the name, as the test in ReceiptTests.cs expects.",
            [
                ("tests/Shop.Tests/ReceiptTests.cs", ReceiptTests("""

                        [Fact]
                        public void Print_HasThePhoneAfterTheName()
                        {
                            var customer = new Customer { Name = "Mona", City = "Cairo", Phone = "0100 200" };
                            Assert.Equal("Customer: Mona, 0100 200\nCity: Cairo\nTotal: 12.50", Receipt.Print(customer, 12.5m));
                        }
                    """))
            ],
            """
            using Shop;
            using Xunit;

            public class HiddenTests
            {
                [Fact]
                public void WithoutAPhone_ItIsAsBefore() =>
                    Assert.StartsWith("Customer: Ali", Receipt.Print(new Customer { Name = "Ali", City = "Giza" }, 3m));

                [Fact]
                public void APhone_IsPrinted() =>
                    Assert.Equal("Customer: Ali, 7\nCity: Giza\nTotal: 3.00", Receipt.Print(new Customer { Name = "Ali", City = "Giza", Phone = "7" }, 3m));
            }
            """)
    };

    private void WriteProject(Job job)
    {
        // Without a source nothing can be downloaded: the packages are in the cache of this PC, or the build fails.
        _project.Write("nuget.config", "<configuration>\n  <packageSources>\n    <clear />\n  </packageSources>\n</configuration>\n");
        _project.Write(".gitignore", "bin/\nobj/\n");
        _project.Write("Shop.slnx", "<Solution>\n  <Project Path=\"src/Shop/Shop.csproj\" />\n  <Project Path=\"tests/Shop.Tests/Shop.Tests.csproj\" />\n</Solution>\n");
        const string Properties = "  <PropertyGroup>\n    <TargetFramework>net10.0</TargetFramework>\n    <Nullable>enable</Nullable>\n    <ImplicitUsings>enable</ImplicitUsings>\n  </PropertyGroup>\n";
        _project.Write("src/Shop/Shop.csproj", $"<Project Sdk=\"Microsoft.NET.Sdk\">\n{Properties}</Project>\n");
        _project.Write("tests/Shop.Tests/Shop.Tests.csproj", $"""
            <Project Sdk="Microsoft.NET.Sdk">
            {Properties}  <ItemGroup>
                <PackageReference Include="Microsoft.NET.Test.Sdk" Version="17.14.1" />
                <PackageReference Include="xunit" Version="2.9.3" />
                <PackageReference Include="xunit.runner.visualstudio" Version="3.1.4" />
                <ProjectReference Include="../../src/Shop/Shop.csproj" />
              </ItemGroup>
            </Project>

            """);
        _project.Write("src/Shop/Order.cs", Jobs["discount"].Files[0].Content.Replace("DiscountPercent / 100", "DiscountPercent / 100m", StringComparison.Ordinal));
        _project.Write("src/Shop/Customer.cs", "namespace Shop;\n\npublic class Customer\n{\n    public string Name { get; set; } = \"\";\n\n    public string City { get; set; } = \"\";\n}\n");
        _project.Write("src/Shop/Receipt.cs", """
            using System.Globalization;

            namespace Shop;

            public static class Receipt
            {
                public static string Print(Customer customer, decimal total)
                {
                    string[] lines =
                    [
                        $"Customer: {customer.Name}",
                        $"City: {customer.City}",
                        "Total: " + total.ToString("F2", CultureInfo.InvariantCulture)
                    ];
                    return string.Join("\n", lines);
                }
            }

            """);
        _project.Write("tests/Shop.Tests/OrderTests.cs", OrderTests(string.Empty));
        _project.Write("tests/Shop.Tests/ReceiptTests.cs", ReceiptTests(string.Empty));
        foreach ((string path, string content) in job.Files)
        {
            _project.Write(path, content);
        }

        _project.Commit();
    }

    private static string OrderTests(string more) => $$"""
        using Shop;
        using Xunit;

        namespace Shop.Tests;

        public class OrderTests
        {
            [Fact]
            public void Total_AddsThePrices()
            {
                var order = new Order();
                order.Add(20m);
                order.Add(5.5m);
                Assert.Equal(25.5m, order.Total());
            }
        {{more}}
        }

        """;

    private static string ReceiptTests(string more) => $$"""
        using Shop;
        using Xunit;

        namespace Shop.Tests;

        public class ReceiptTests
        {
            [Fact]
            public void Print_HasTheTotal() => Assert.EndsWith("Total: 3.00", Receipt.Print(new Customer { Name = "Ali", City = "Giza" }, 3m));
        {{more}}
        }

        """;

    /// <summary>The highest memory in use on the graphics card, of all programs together; 0 where nvidia-smi is missing.</summary>
    private sealed class CardMemory : IDisposable
    {
        private readonly Process? _smi;
        private int _peak;

        public CardMemory()
        {
            try
            {
                _smi = Process.Start(new ProcessStartInfo("nvidia-smi", "--query-gpu=memory.used --format=csv,noheader,nounits -lms 500") { RedirectStandardOutput = true, UseShellExecute = false, CreateNoWindow = true });
            }
            catch (System.ComponentModel.Win32Exception)
            {
                return;
            }

            _smi!.OutputDataReceived += (_, e) => _peak = int.TryParse(e.Data, CultureInfo.InvariantCulture, out int used) ? Math.Max(_peak, used) : _peak;
            _smi.BeginOutputReadLine();
        }

        public int Peak => _peak;

        public void Dispose()
        {
            if (_smi is not null)
            {
                _smi.Kill();
                _smi.Dispose();
            }
        }
    }
}
