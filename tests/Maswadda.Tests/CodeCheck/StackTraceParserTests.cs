using Maswadda.Application.CodeCheck;
using Xunit;

namespace Maswadda.Tests.CodeCheck;

[Trait("Category", "CodeCheck")]
public sealed class StackTraceParserTests
{
    [Fact]
    public void DotNet_ExceptionWithFileFrames_ParsesTypeMessageAndUserFrames()
    {
        const string trace = """
            Unhandled exception. System.NullReferenceException: Object reference not set to an instance of an object.
               at Shop.Orders.OrderService.Submit(Order order) in D:\Projects\Shop\src\Shop\Orders\OrderService.cs:line 42
               at Shop.Program.Main(String[] args) in D:\Projects\Shop\src\Shop\Program.cs:line 12
               at System.Threading.Tasks.Task.Execute()
            """;

        ParsedError error = Assert.Single(StackTraceParser.Parse(trace));

        Assert.Equal(TraceLanguage.DotNet, error.Language);
        Assert.Equal("System.NullReferenceException", error.ErrorType);
        Assert.StartsWith("Object reference not set", error.Message);
        Assert.Equal(3, error.Frames.Count);
        Assert.Equal(@"D:\Projects\Shop\src\Shop\Orders\OrderService.cs", error.Frames[0].FilePath);
        Assert.Equal(42, error.Frames[0].Line);
        Assert.Equal("Shop.Orders.OrderService.Submit(Order order)", error.Frames[0].Method);
        Assert.False(error.Frames[0].IsExternal);
        Assert.True(error.Frames[2].IsExternal);
        Assert.Null(error.Frames[2].FilePath);
        Assert.Equal(42, error.TopUserFrame!.Line);
    }

    [Fact]
    public void DotNet_InnerException_IsSplitIntoItsOwnError()
    {
        const string trace = """
            System.InvalidOperationException: Submit failed ---> System.Collections.Generic.KeyNotFoundException: The given key 'sku-1' was not present in the dictionary.
               at Shop.Catalog.Find(String sku) in C:\src\Shop\Catalog.cs:line 18
               --- End of inner exception stack trace ---
               at Shop.Orders.OrderService.Submit(Order order) in C:\src\Shop\Orders\OrderService.cs:line 44
            """;

        IReadOnlyList<ParsedError> errors = StackTraceParser.Parse(trace);

        Assert.Equal(2, errors.Count);
        ParsedError inner = errors.Single(e => e.ErrorType == "System.Collections.Generic.KeyNotFoundException");
        ParsedError outer = errors.Single(e => e.ErrorType == "System.InvalidOperationException");
        Assert.Equal(18, Assert.Single(inner.Frames).Line);
        Assert.Equal(44, Assert.Single(outer.Frames).Line);
        Assert.Equal("Submit failed", outer.Message);
    }

    [Fact]
    public void MsBuild_CompilerError_ParsesFileLineColumnAndCode()
    {
        const string output = @"  1>D:\Projects\Shop\src\Shop\Program.cs(12,30): error CS1002: ; expected [D:\Projects\Shop\src\Shop\Shop.csproj]";

        ParsedError error = Assert.Single(StackTraceParser.Parse(output));

        Assert.Equal(ParsedErrorKind.CompileError, error.Kind);
        Assert.Equal("CS1002", error.Code);
        Assert.Equal("; expected", error.Message);
        StackFrameRef frame = Assert.Single(error.Frames);
        Assert.Equal(@"D:\Projects\Shop\src\Shop\Program.cs", frame.FilePath);
        Assert.Equal(12, frame.Line);
        Assert.Equal(30, frame.Column);
        Assert.Equal(TraceLanguage.DotNet, error.Language);
    }

    [Fact]
    public void Python_Traceback_FramesAreInnermostFirstAndExceptionIsRead()
    {
        const string trace = """
            Traceback (most recent call last):
              File "/app/main.py", line 20, in <module>
                main()
              File "/app/main.py", line 15, in main
                total = compute(items)
              File "/usr/lib/python3.12/json/__init__.py", line 346, in loads
                return _default_decoder.decode(s)
              File "/app/billing.py", line 7, in compute
                return sum(i["price"] for i in items)
                           ~^^^^^^^^^
            KeyError: 'price'
            """;

        ParsedError error = Assert.Single(StackTraceParser.Parse(trace));

        Assert.Equal(TraceLanguage.Python, error.Language);
        Assert.Equal("KeyError", error.ErrorType);
        Assert.Equal("'price'", error.Message);
        Assert.Equal(4, error.Frames.Count);
        Assert.Equal("/app/billing.py", error.Frames[0].FilePath);
        Assert.Equal(7, error.Frames[0].Line);
        Assert.Equal("compute", error.Frames[0].Method);
        Assert.True(error.Frames[1].IsExternal);
        Assert.Equal("/app/billing.py", error.TopUserFrame!.FilePath);
    }

    [Fact]
    public void Python_ChainedExceptions_AreSeparateErrors()
    {
        const string trace = """
            Traceback (most recent call last):
              File "/app/db.py", line 3, in connect
                raise OSError("refused")
            OSError: refused

            The above exception was the direct cause of the following exception:

            Traceback (most recent call last):
              File "/app/main.py", line 9, in <module>
                connect()
            RuntimeError: database unavailable
            """;

        IReadOnlyList<ParsedError> errors = StackTraceParser.Parse(trace);

        Assert.Equal(["OSError", "RuntimeError"], errors.Select(e => e.ErrorType!).ToArray());
    }

    [Fact]
    public void Node_V8Trace_ParsesFramesAndMarksInternalsExternal()
    {
        const string trace = """
            /app/src/server.js:10
                const name = user.profile.name;
                                          ^

            TypeError: Cannot read properties of undefined (reading 'name')
                at getName (/app/src/server.js:10:27)
                at async handler (file:///C:/work/api/src/routes.ts:22:9)
                at Layer.handle (/app/node_modules/express/lib/router/layer.js:95:5)
                at process.processTicksAndRejections (node:internal/process/task_queues:95:5)
            """;

        ParsedError error = Assert.Single(StackTraceParser.Parse(trace));

        Assert.Equal(TraceLanguage.JavaScript, error.Language);
        Assert.Equal("TypeError", error.ErrorType);
        Assert.Equal(4, error.Frames.Count);
        Assert.Equal("/app/src/server.js", error.Frames[0].FilePath);
        Assert.Equal(10, error.Frames[0].Line);
        Assert.Equal(27, error.Frames[0].Column);
        Assert.Equal("getName", error.Frames[0].Method);
        Assert.Equal("C:/work/api/src/routes.ts", error.Frames[1].FilePath);
        Assert.True(error.Frames[2].IsExternal);
        Assert.True(error.Frames[3].IsExternal);
    }

    [Fact]
    public void Firefox_Trace_IsParsed()
    {
        const string trace = """
            ReferenceError: total is not defined
            render@http://localhost:3000/static/js/app.js:41:13
            @http://localhost:3000/static/js/app.js:90:1
            """;

        ParsedError error = Assert.Single(StackTraceParser.Parse(trace));

        Assert.Equal("ReferenceError", error.ErrorType);
        Assert.Equal(2, error.Frames.Count);
        Assert.Equal("render", error.Frames[0].Method);
        Assert.Equal(41, error.Frames[0].Line);
    }

    [Fact]
    public void TypeScript_TscErrors_BothFormats()
    {
        const string output = """
            src/cart.ts(14,7): error TS2322: Type 'string' is not assignable to type 'number'.
            src/api.ts:3:10 - error TS2304: Cannot find name 'fetchJson'.
            """;

        IReadOnlyList<ParsedError> errors = StackTraceParser.Parse(output);

        Assert.Equal(2, errors.Count);
        Assert.All(errors, e => Assert.Equal(ParsedErrorKind.CompileError, e.Kind));
        Assert.All(errors, e => Assert.Equal(TraceLanguage.JavaScript, e.Language));
        Assert.Equal("TS2322", errors[0].Code);
        Assert.Equal(14, errors[0].Frames[0].Line);
        Assert.Equal("src/api.ts", errors[1].Frames[0].FilePath);
        Assert.Equal(3, errors[1].Frames[0].Line);
    }

    [Fact]
    public void Java_TraceWithCausedBy_InfersPackagePaths()
    {
        const string trace = """
            Exception in thread "main" java.lang.IllegalStateException: Order has no customer
                at com.shop.orders.OrderService.submit(OrderService.java:42)
                at com.shop.Main.main(Main.java:8)
            Caused by: java.lang.NullPointerException: Cannot invoke "Customer.getId()" because "c" is null
                at com.shop.orders.CustomerLookup.idOf(CustomerLookup.java:17)
                at java.base/java.util.Optional.map(Optional.java:260)
                ... 2 more
            """;

        IReadOnlyList<ParsedError> errors = StackTraceParser.Parse(trace);

        Assert.Equal(2, errors.Count);
        ParsedError outer = errors[0];
        Assert.Equal(TraceLanguage.Java, outer.Language);
        Assert.Equal("java.lang.IllegalStateException", outer.ErrorType);
        Assert.Equal("com/shop/orders/OrderService.java", outer.Frames[0].FilePath);
        Assert.Equal(42, outer.Frames[0].Line);

        ParsedError cause = errors[1];
        Assert.Equal("java.lang.NullPointerException", cause.ErrorType);
        Assert.Equal("com/shop/orders/CustomerLookup.java", cause.Frames[0].FilePath);
        Assert.True(cause.Frames[1].IsExternal);
        Assert.Equal("java.util.Optional.map", cause.Frames[1].Method);
    }

    [Fact]
    public void Kotlin_FrameWithoutPackageHeader_IsJava()
    {
        const string trace = """
            java.lang.ArithmeticException: / by zero
                at com.shop.MathKt.ratio(Math.kt:5)
            """;

        ParsedError error = Assert.Single(StackTraceParser.Parse(trace));

        Assert.Equal(TraceLanguage.Java, error.Language);
        Assert.Equal("com/shop/Math.kt", error.Frames[0].FilePath);
    }

    [Fact]
    public void Rust_NewPanicFormat_WithBacktrace()
    {
        const string trace = """
            thread 'main' panicked at src/main.rs:5:13:
            called `Option::unwrap()` on a `None` value
            stack backtrace:
               0: rust_begin_unwind
                         at /rustc/90b35a6239c3d8bdabc530a6a0816f7ff89a0aaf/library/std/src/panicking.rs:665:5
               1: core::panicking::panic
               2: shop::lookup
                         at ./src/lookup.rs:12:9
               3: shop::main
                         at ./src/main.rs:5:13
            note: Some details are omitted, run with `RUST_BACKTRACE=full` for a verbose backtrace.
            """;

        ParsedError error = Assert.Single(StackTraceParser.Parse(trace));

        Assert.Equal(TraceLanguage.Rust, error.Language);
        Assert.Equal(ParsedErrorKind.Panic, error.Kind);
        Assert.Equal("panic: unwrap on None", error.ErrorType);
        Assert.Contains("Option::unwrap()", error.Message);
        Assert.Equal("src/main.rs", error.Frames[0].FilePath);
        StackFrameRef lookup = error.Frames.Single(f => f.Method == "shop::lookup");
        Assert.Equal("src/lookup.rs", lookup.FilePath);
        Assert.Equal(12, lookup.Line);
        Assert.False(lookup.IsExternal);
        Assert.True(error.Frames.Single(f => f.Method == "rust_begin_unwind").IsExternal);
        Assert.True(error.Frames.Single(f => f.Method == "core::panicking::panic").IsExternal);
    }

    [Fact]
    public void Rust_OldPanicFormat_AndCompileError()
    {
        const string text = """
            thread 'main' panicked at 'index out of bounds: the len is 3 but the index is 7', src/cart.rs:21:5

            error[E0382]: borrow of moved value: `items`
             --> src/main.rs:9:20
              |
            7 |     let moved = items;
              |                 ----- value moved here
            """;

        IReadOnlyList<ParsedError> errors = StackTraceParser.Parse(text);

        Assert.Equal(2, errors.Count);
        Assert.Equal("panic: index out of bounds", errors[0].ErrorType);
        Assert.Equal(21, errors[0].Frames[0].Line);
        Assert.Equal(ParsedErrorKind.CompileError, errors[1].Kind);
        Assert.Equal("E0382", errors[1].Code);
        Assert.Equal("src/main.rs", errors[1].Frames[0].FilePath);
        Assert.Equal(9, errors[1].Frames[0].Line);
    }

    [Fact]
    public void PlainProse_HasNoErrors()
    {
        Assert.Empty(StackTraceParser.Parse("Please make the checkout page faster and keep the API unchanged."));
        Assert.Empty(StackTraceParser.Parse(null));
    }

    [Theory]
    [InlineData("file:///C:/work/app.ts", "C:/work/app.ts")]
    [InlineData("webpack:///./src/App.jsx", "src/App.jsx")]
    [InlineData("./src/main.rs", "src/main.rs")]
    [InlineData("/app/My%20File.js", "/app/My File.js")]
    public void NormalizePath_StripsSchemesAndPrefixes(string input, string expected) =>
        Assert.Equal(expected, StackTraceParser.NormalizePath(input));
}
