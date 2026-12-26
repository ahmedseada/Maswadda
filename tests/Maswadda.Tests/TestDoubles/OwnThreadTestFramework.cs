using System.Reflection;
using Maswadda.App.Services;
using Xunit;
using Xunit.Abstractions;
using Xunit.Sdk;

[assembly: TestFramework("Maswadda.Tests.TestDoubles.OwnThreadTestFramework", "Maswadda.Tests")]

namespace Maswadda.Tests.TestDoubles;

/// <summary>
/// xunit as it is, except that each test runs on a <see cref="TestThread"/> of its own, from its constructor to its disposal.
/// xunit has no setting for that, so the runners are only passed down to the one method that starts a test. It also sets what
/// holds for all tests.
/// </summary>
public sealed class OwnThreadTestFramework : XunitTestFramework
{
    public OwnThreadTestFramework(IMessageSink messages)
        : base(messages) => QuickDisk.PatienceOfTests = TimeSpan.FromMinutes(1);

    protected override ITestFrameworkExecutor CreateExecutor(AssemblyName assemblyName) =>
        new Executor(assemblyName, SourceInformationProvider, DiagnosticMessageSink);

    private sealed class Executor(AssemblyName name, ISourceInformationProvider source, IMessageSink diagnostics)
        : XunitTestFrameworkExecutor(name, source, diagnostics)
    {
        protected override async void RunTestCases(IEnumerable<IXunitTestCase> testCases, IMessageSink messages, ITestFrameworkExecutionOptions options)
        {
            using var runner = new AssemblyRunner(TestAssembly, testCases, DiagnosticMessageSink, messages, options);
            await runner.RunAsync();
        }
    }

    private sealed class AssemblyRunner(ITestAssembly assembly, IEnumerable<IXunitTestCase> cases, IMessageSink diagnostics, IMessageSink messages, ITestFrameworkExecutionOptions options)
        : XunitTestAssemblyRunner(assembly, cases, diagnostics, messages, options)
    {
        /// <summary>First all others, side by side; then those that run alone, as one collection of <see cref="PauseTests"/>.</summary>
        protected override async Task<RunSummary> RunTestCollectionsAsync(IMessageBus bus, CancellationTokenSource cancel)
        {
            ILookup<bool, IXunitTestCase> byAlone = TestCases.ToLookup(c =>
                c.TestMethod.Method.GetCustomAttributes(typeof(RunsAloneAttribute)).Any() || c.TestMethod.TestClass.Class.GetCustomAttributes(typeof(RunsAloneAttribute)).Any());
            TestCases = byAlone[false];
            RunSummary all = await base.RunTestCollectionsAsync(bus, cancel);
            if (byAlone[true].Any() && !cancel.IsCancellationRequested)
            {
                var pauses = new TestCollection(TestAssembly, new ReflectionTypeInfo(typeof(PauseTests)), PauseTests.Name + ", one test at a time");
                all.Aggregate(await RunTestCollectionAsync(bus, pauses, byAlone[true], cancel));
            }

            return all;
        }

        protected override Task<RunSummary> RunTestCollectionAsync(IMessageBus bus, ITestCollection collection, IEnumerable<IXunitTestCase> cases, CancellationTokenSource cancel) =>
            new CollectionRunner(collection, cases, DiagnosticMessageSink, bus, TestCaseOrderer, new ExceptionAggregator(Aggregator), cancel).RunAsync();
    }

    private sealed class CollectionRunner(ITestCollection collection, IEnumerable<IXunitTestCase> cases, IMessageSink diagnostics, IMessageBus bus, ITestCaseOrderer orderer, ExceptionAggregator errors, CancellationTokenSource cancel)
        : XunitTestCollectionRunner(collection, cases, diagnostics, bus, orderer, errors, cancel)
    {
        protected override Task<RunSummary> RunTestClassAsync(ITestClass testClass, IReflectionTypeInfo type, IEnumerable<IXunitTestCase> cases) =>
            new ClassRunner(testClass, type, cases, DiagnosticMessageSink, MessageBus, TestCaseOrderer, new ExceptionAggregator(Aggregator), CancellationTokenSource, CollectionFixtureMappings).RunAsync();
    }

    private sealed class ClassRunner(ITestClass testClass, IReflectionTypeInfo type, IEnumerable<IXunitTestCase> cases, IMessageSink diagnostics, IMessageBus bus, ITestCaseOrderer orderer, ExceptionAggregator errors, CancellationTokenSource cancel, IDictionary<Type, object> fixtures)
        : XunitTestClassRunner(testClass, type, cases, diagnostics, bus, orderer, errors, cancel, fixtures)
    {
        protected override Task<RunSummary> RunTestMethodAsync(ITestMethod method, IReflectionMethodInfo info, IEnumerable<IXunitTestCase> cases, object[] constructorArguments) =>
            new MethodRunner(method, Class, info, cases, DiagnosticMessageSink, MessageBus, new ExceptionAggregator(Aggregator), CancellationTokenSource, constructorArguments).RunAsync();
    }

    private sealed class MethodRunner(ITestMethod method, IReflectionTypeInfo type, IReflectionMethodInfo info, IEnumerable<IXunitTestCase> cases, IMessageSink diagnostics, IMessageBus bus, ExceptionAggregator errors, CancellationTokenSource cancel, object[] constructorArguments)
        : XunitTestMethodRunner(method, type, info, cases, diagnostics, bus, errors, cancel, constructorArguments)
    {
        protected override Task<RunSummary> RunTestCaseAsync(IXunitTestCase testCase) => TestThread.RunAsync(() => base.RunTestCaseAsync(testCase));
    }
}
