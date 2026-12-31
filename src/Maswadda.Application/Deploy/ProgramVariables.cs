using System.Buffers.Binary;
using System.Reflection.Emit;
using System.Reflection.Metadata;
using System.Reflection.Metadata.Ecma335;
using System.Reflection.PortableExecutable;
using System.Text.RegularExpressions;

namespace Maswadda.Application.Deploy;

/// <param name="IsKey">Asked from the configuration, which has the environment in it: "VAULT_ADDR", not "Vault:Address".</param>
/// <param name="OnlyWindows">It is asked only from Windows' own variables, so the app does not see a value that IIS gives it.</param>
public sealed record ReadName(string Name, string Program, bool IsKey, bool OnlyWindows);

/// <summary>
/// The names that programs and libraries ask the environment for. They are read as files and never loaded. A name is followed through
/// constants, fields, local variables, lists that are written out, and the app's own methods that get it handed over.
/// </summary>
public static partial class ProgramVariables
{
    private const int MaxRounds = 5;
    private const int MaxTexts = 50;

    private static readonly Dictionary<ushort, OpCode> Codes = typeof(OpCodes).GetFields().Where(f => f.FieldType == typeof(OpCode)).Select(f => (OpCode)f.GetValue(null)!).ToDictionary(o => (ushort)o.Value);

    private enum Kind
    {
        Variable,
        Expanded,
        Key
    }

    /// <summary>A method that asks for a variable.</summary>
    /// <param name="Name">Which of its arguments is the name; "this" counts.</param>
    /// <param name="Target">Which one says where to look; -1 for none.</param>
    private sealed record Ask(Kind Kind, int Name, int Target, bool OnlyWindows);

    /// <summary>What is known of a value while the code is read.</summary>
    private sealed class Known
    {
        public HashSet<string> Texts { get; } = new(StringComparer.Ordinal);

        /// <summary>It is an argument of this method: "Lib.Env::Get/1", 0.</summary>
        public (string Method, int Index)? Argument { get; init; }

        public int? Number { get; init; }

        public bool Take(Known? other)
        {
            int before = Texts.Count;
            Texts.UnionWith((other?.Texts ?? []).Take(MaxTexts - Texts.Count));
            return Texts.Count > before;
        }
    }

    /// <summary>What all programs of an app have in common.</summary>
    private sealed class Shared
    {
        public Dictionary<string, Ask> Asks { get; } = new(StringComparer.Ordinal);

        public Dictionary<string, Known> Fields { get; } = new(StringComparer.Ordinal);

        /// <summary>By name and kind; false when one place looks elsewhere, too.</summary>
        public Dictionary<(string Name, string Program, bool IsKey), bool> Found { get; } = [];

        /// <summary>Something was learned that an earlier part of the code can need.</summary>
        public bool HasNews { get; set; }
    }

    /// <param name="files">The app and its own libraries, together: one can hand a name over to another.</param>
    public static IReadOnlyList<ReadName> Read(IReadOnlyList<string> files, CancellationToken ct = default) =>
        Read([.. files.Select(f => (Path.GetFileName(f), (Func<Stream>)(() => File.OpenRead(f))))], ct);

    /// <param name="files">Each with its name and what opens it; it is opened several times.</param>
    public static IReadOnlyList<ReadName> Read(IReadOnlyList<(string Name, Func<Stream> Open)> files, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(files);
        var shared = new Shared();
        for (int round = 0; round < MaxRounds; round++)
        {
            shared.HasNews = false;
            foreach ((string file, Func<Stream> open) in files)
            {
                try
                {
                    using Stream stream = open();
                    using var program = new PEReader(stream);
                    if (program.HasMetadata)
                    {
                        new Reader(program, file, shared, ct).Read();
                    }
                }
                catch (Exception ex) when (ex is BadImageFormatException or InvalidOperationException or IOException or UnauthorizedAccessException or ArgumentException or OverflowException)
                {
                    // No program of .NET, or a broken one: what was found so far counts.
                }
            }

            if (!shared.HasNews)
            {
                break;
            }
        }

        return [.. shared.Found.Select(f => new ReadName(f.Key.Name, f.Key.Program, f.Key.IsKey, f.Value))];
    }

    private sealed class Reader(PEReader program, string file, Shared shared, CancellationToken ct)
    {
        private readonly MetadataReader _reader = program.GetMetadataReader();
        private readonly Dictionary<int, Ask?> _asks = [];
        private readonly Dictionary<int, (int Pops, bool Returns)> _shapes = [];

        public void Read()
        {
            if (!MayAsk())
            {
                return;
            }

            foreach (MethodDefinitionHandle handle in _reader.MethodDefinitions)
            {
                ct.ThrowIfCancellationRequested();
                if (_reader.GetMethodDefinition(handle) is { RelativeVirtualAddress: > 0 } method && program.GetMethodBody(method.RelativeVirtualAddress).GetILBytes() is { } code)
                {
                    InMethod(code, handle, method);
                }
            }
        }

        /// <summary>Most libraries ask for nothing, and their code need not be read.</summary>
        private bool MayAsk() => _reader.MemberReferences.Any(h => AskOf(h) is not null) || _reader.MethodDefinitions.Any(h => AskOf(h) is not null);

        private Ask? AskOf(EntityHandle handle)
        {
            int token = MetadataTokens.GetToken(handle);
            if (_asks.TryGetValue(token, out Ask? known))
            {
                return known;
            }

            return _asks[token] = handle.Kind switch
            {
                HandleKind.MethodSpecification => AskOf(_reader.GetMethodSpecification((MethodSpecificationHandle)handle).Method),
                HandleKind.MemberReference => Known(_reader.GetMemberReference((MemberReferenceHandle)handle)) ?? shared.Asks.GetValueOrDefault(KeyOf(handle)),
                HandleKind.MethodDefinition => shared.Asks.GetValueOrDefault(KeyOf(handle)),
                _ => null
            };
        }

        /// <summary>The methods of .NET itself.</summary>
        private Ask? Known(MemberReference member)
        {
            string name = _reader.GetString(member.Name);
            if (member.GetKind() != MemberReferenceKind.Method || name is not ("GetEnvironmentVariable" or "ExpandEnvironmentVariables" or "get_Item" or "GetSection" or "GetValue"))
            {
                return null;
            }

            int count = ShapeOf(member.Signature).Count;
            return (TypeOf(member.Parent), name) switch
            {
                ("System.Environment", "GetEnvironmentVariable") => new Ask(Kind.Variable, 0, count > 1 ? 1 : -1, OnlyWindows: false),
                ("System.Environment", "ExpandEnvironmentVariables") => new Ask(Kind.Expanded, 0, -1, OnlyWindows: false),
                ("Microsoft.Extensions.Configuration.IConfiguration" or "Microsoft.Extensions.Configuration.IConfigurationRoot" or "Microsoft.Extensions.Configuration.ConfigurationManager", "get_Item" or "GetSection") => new Ask(Kind.Key, 1, -1, OnlyWindows: false),
                ("Microsoft.Extensions.Configuration.ConfigurationBinder", "GetValue") => new Ask(Kind.Key, _reader.GetBlobReader(member.Signature).ReadSignatureHeader().IsGeneric ? 1 : 2, -1, OnlyWindows: false),
                _ => null
            };
        }

        private string TypeOf(EntityHandle type)
        {
            switch (type.Kind)
            {
                case HandleKind.TypeReference:
                    TypeReference reference = _reader.GetTypeReference((TypeReferenceHandle)type);
                    return reference.ResolutionScope.Kind == HandleKind.TypeReference ? $"{TypeOf(reference.ResolutionScope)}+{_reader.GetString(reference.Name)}" : $"{_reader.GetString(reference.Namespace)}.{_reader.GetString(reference.Name)}";
                case HandleKind.TypeDefinition:
                    TypeDefinition definition = _reader.GetTypeDefinition((TypeDefinitionHandle)type);
                    return definition.GetDeclaringType() is { IsNil: false } outer ? $"{TypeOf(outer)}+{_reader.GetString(definition.Name)}" : $"{_reader.GetString(definition.Namespace)}.{_reader.GetString(definition.Name)}";
                default:
                    return string.Empty; // of a generic type: nothing is known about it
            }
        }

        /// <summary>The same for a method in its own library and in one that calls it.</summary>
        private string KeyOf(EntityHandle handle) => handle.Kind switch
        {
            HandleKind.MethodDefinition when _reader.GetMethodDefinition((MethodDefinitionHandle)handle) is var m => KeyOf(TypeOf(m.GetDeclaringType()), m),
            HandleKind.MemberReference when _reader.GetMemberReference((MemberReferenceHandle)handle) is var m => $"{TypeOf(m.Parent)}::{_reader.GetString(m.Name)}/{ShapeOf(m.Signature).Count}",
            _ => string.Empty
        };

        private string KeyOf(string type, MethodDefinition method) => $"{type}::{_reader.GetString(method.Name)}/{ShapeOf(method.Signature).Count}";

        private (int Count, bool Returns, bool HasThis) ShapeOf(BlobHandle signature)
        {
            BlobReader blob = _reader.GetBlobReader(signature);
            SignatureHeader header = blob.ReadSignatureHeader();
            if (header.IsGeneric)
            {
                blob.ReadCompressedInteger();
            }

            int count = blob.ReadCompressedInteger();
            SignatureTypeCode returns = blob.ReadSignatureTypeCode();
            while (returns is SignatureTypeCode.RequiredModifier or SignatureTypeCode.OptionalModifier)
            {
                blob.ReadTypeHandle();
                returns = blob.ReadSignatureTypeCode();
            }

            return (count, returns != SignatureTypeCode.Void, header.IsInstance);
        }

        /// <summary>How many values a call takes, and whether it gives one.</summary>
        private (int Pops, bool Returns) ShapeOf(int token, bool isNew)
        {
            if (!_shapes.TryGetValue(token, out (int Pops, bool Returns) shape))
            {
                EntityHandle handle = MetadataTokens.EntityHandle(token);
                if (handle.Kind == HandleKind.MethodSpecification)
                {
                    handle = _reader.GetMethodSpecification((MethodSpecificationHandle)handle).Method;
                }

                (int count, bool returns, bool hasThis) = ShapeOf(handle.Kind == HandleKind.MethodDefinition ? _reader.GetMethodDefinition((MethodDefinitionHandle)handle).Signature : _reader.GetMemberReference((MemberReferenceHandle)handle).Signature);
                _shapes[token] = shape = (count + (hasThis ? 1 : 0), returns);
            }

            return isNew ? (shape.Pops - 1, true) : shape;
        }

        private void InMethod(byte[] code, MethodDefinitionHandle handle, MethodDefinition method)
        {
            string key = KeyOf(handle);
            List<Known?> stack = [];
            Dictionary<int, Known?> locals = [];
            Dictionary<int, List<Known?>> later = []; // what the stack has where a jump leads to
            bool isReached = true;
            for (int at = 0; at < code.Length;)
            {
                if (later.Remove(at, out List<Known?>? from))
                {
                    stack = isReached ? Joined(stack, from) : from;
                }
                else if (!isReached)
                {
                    stack = [];
                }

                isReached = true;
                ushort number = code[at++];
                if (number == 0xFE && at < code.Length)
                {
                    number = (ushort)(0xFE00 | code[at++]);
                }

                if (!Codes.TryGetValue(number, out OpCode operation) || SizeOf(operation, code, at) is not (>= 0 and var size) || at + size > code.Length)
                {
                    return;
                }

                int value = operation.OperandType == OperandType.ShortInlineVar ? code[at] : size == 1 ? (sbyte)code[at] : size == 2 ? BinaryPrimitives.ReadUInt16LittleEndian(code.AsSpan(at)) : size >= 4 ? BinaryPrimitives.ReadInt32LittleEndian(code.AsSpan(at)) : 0;
                int next = at + size;
                switch (number)
                {
                    case 0x72: // ldstr
                        var text = new Known();
                        text.Texts.Add(_reader.GetUserString(MetadataTokens.UserStringHandle(value & 0xFFFFFF)));
                        stack.Add(text);
                        break;
                    case >= 0x02 and <= 0x05: // ldarg.0 to ldarg.3
                        stack.Add(new Known { Argument = (key, number - 0x02) });
                        break;
                    case 0x0E or 0xFE09: // ldarg
                        stack.Add(new Known { Argument = (key, value) });
                        break;
                    case >= 0x15 and <= 0x1E: // ldc.i4.m1 to ldc.i4.8
                        stack.Add(new Known { Number = number - 0x16 });
                        break;
                    case 0x1F or 0x20: // ldc.i4
                        stack.Add(new Known { Number = value });
                        break;
                    case >= 0x06 and <= 0x09: // ldloc.0 to ldloc.3
                        stack.Add(locals.GetValueOrDefault(number - 0x06));
                        break;
                    case 0x11 or 0xFE0C: // ldloc
                        stack.Add(locals.GetValueOrDefault(value));
                        break;
                    case >= 0x0A and <= 0x0D: // stloc.0 to stloc.3
                        locals[number - 0x0A] = Pop(stack);
                        break;
                    case 0x13 or 0xFE0E: // stloc
                        locals[value] = Pop(stack);
                        break;
                    case 0x25: // dup
                        Known? top = Pop(stack);
                        stack.AddRange([top, top]);
                        break;
                    case 0x7B or 0x7E: // ldfld, ldsfld
                        Known? field = shared.Fields.GetValueOrDefault(FieldOf(value));
                        if (number == 0x7B)
                        {
                            Pop(stack);
                        }

                        stack.Add(field);
                        break;
                    case 0x7D or 0x80: // stfld, stsfld
                        Keep(FieldOf(value), Pop(stack));
                        if (number == 0x7D)
                        {
                            Pop(stack);
                        }

                        break;
                    case 0x8D: // newarr
                        Pop(stack);
                        stack.Add(new Known());
                        break;
                    case 0xA2: // stelem.ref
                        Known? element = Pop(stack);
                        Pop(stack);
                        Pop(stack)?.Take(element);
                        break;
                    case 0x9A: // ldelem.ref
                        Pop(stack);
                        break; // the list stands for each text in it
                    case 0x28 or 0x6F or 0x73: // call, callvirt, newobj
                        Call(value, isNew: number == 0x73, stack);
                        break;
                    default:
                        Plain(operation, stack);
                        break;
                }

                if (operation.OperandType is OperandType.InlineBrTarget or OperandType.ShortInlineBrTarget)
                {
                    Leads(next + value, next);
                }
                else if (operation.OperandType == OperandType.InlineSwitch)
                {
                    for (int i = 0; i < value; i++)
                    {
                        Leads(next + BinaryPrimitives.ReadInt32LittleEndian(code.AsSpan(at + 4 + (4 * i))), next);
                    }
                }

                isReached = operation.FlowControl is not (FlowControl.Branch or FlowControl.Return or FlowControl.Throw);
                at = next;
            }

            void Leads(int to, int next)
            {
                if (to >= next)
                {
                    later[to] = later.TryGetValue(to, out List<Known?>? other) ? Joined(other, stack) : [.. stack];
                }
            }
        }

        private static int SizeOf(OpCode operation, byte[] code, int at) => operation.OperandType switch
        {
            OperandType.InlineNone => 0,
            OperandType.ShortInlineBrTarget or OperandType.ShortInlineI or OperandType.ShortInlineVar => 1,
            OperandType.InlineVar => 2,
            OperandType.InlineI8 or OperandType.InlineR => 8,
            OperandType.InlineSwitch => at + 4 <= code.Length && BinaryPrimitives.ReadInt32LittleEndian(code.AsSpan(at)) is >= 0 and < 1_000_000 and var ways ? 4 + (4 * ways) : -1,
            _ => 4
        };

        /// <summary>Two ways lead here, such as those of "a ? b : c".</summary>
        private static List<Known?> Joined(List<Known?> one, List<Known?> other)
        {
            if (one.Count != other.Count)
            {
                return one.Count > other.Count ? one : [.. other];
            }

            return [.. one.Zip(other, (a, b) =>
            {
                if (a is null || b is null || ReferenceEquals(a, b))
                {
                    return a ?? b;
                }

                var both = new Known { Argument = a.Argument ?? b.Argument, Number = a.Number == b.Number ? a.Number : null };
                both.Take(a);
                both.Take(b);
                return both;
            })];
        }

        private static Known? Pop(List<Known?> stack)
        {
            if (stack.Count == 0)
            {
                return null;
            }

            Known? top = stack[^1];
            stack.RemoveAt(stack.Count - 1);
            return top;
        }

        private static void Plain(OpCode operation, List<Known?> stack)
        {
            if (operation.StackBehaviourPop == StackBehaviour.Varpop)
            {
                stack.Clear(); // ret and calli
            }

            for (int i = CountOf(operation.StackBehaviourPop); i > 0; i--)
            {
                Pop(stack);
            }

            for (int i = CountOf(operation.StackBehaviourPush); i > 0; i--)
            {
                stack.Add(null);
            }
        }

        private static int CountOf(StackBehaviour behaviour) => behaviour switch
        {
            StackBehaviour.Pop0 or StackBehaviour.Push0 or StackBehaviour.Varpop or StackBehaviour.Varpush => 0,
            StackBehaviour.Pop1 or StackBehaviour.Popi or StackBehaviour.Popref or StackBehaviour.Push1 or StackBehaviour.Pushi or StackBehaviour.Pushi8 or StackBehaviour.Pushr4 or StackBehaviour.Pushr8 or StackBehaviour.Pushref => 1,
            StackBehaviour.Pop1_pop1 or StackBehaviour.Popi_pop1 or StackBehaviour.Popi_popi or StackBehaviour.Popi_popi8 or StackBehaviour.Popi_popr4 or StackBehaviour.Popi_popr8 or StackBehaviour.Popref_pop1 or StackBehaviour.Popref_popi or StackBehaviour.Push1_push1 => 2,
            _ => 3
        };

        private string FieldOf(int token)
        {
            EntityHandle handle = MetadataTokens.EntityHandle(token);
            (string type, string name) = handle.Kind switch
            {
                HandleKind.FieldDefinition when _reader.GetFieldDefinition((FieldDefinitionHandle)handle) is var f => (TypeOf(f.GetDeclaringType()), _reader.GetString(f.Name)),
                HandleKind.MemberReference when _reader.GetMemberReference((MemberReferenceHandle)handle) is var m => (TypeOf(m.Parent), _reader.GetString(m.Name)),
                _ => (string.Empty, string.Empty)
            };
            return type.Length == 0 ? string.Empty : $"{type}::{name}";
        }

        /// <summary>A field stands for all that is put into it. So does one of a method that waits, which holds its arguments.</summary>
        private void Keep(string field, Known? value)
        {
            if (field.Length == 0 || value is null || (value.Texts.Count == 0 && value.Argument is null))
            {
                return;
            }

            if (!shared.Fields.TryGetValue(field, out Known? known))
            {
                shared.Fields[field] = known = new Known { Argument = value.Argument };
                shared.HasNews = true;
            }

            shared.HasNews |= known.Take(value);
        }

        private void Call(int token, bool isNew, List<Known?> stack)
        {
            (int pops, bool returns) = ShapeOf(token, isNew);
            Known?[] arguments = new Known?[pops];
            for (int i = pops - 1; i >= 0; i--)
            {
                arguments[i] = Pop(stack);
            }

            if (returns)
            {
                stack.Add(null);
            }

            if (AskOf(MetadataTokens.EntityHandle(token)) is not { } ask || ask.Name >= pops || arguments[ask.Name] is not { } name)
            {
                return;
            }

            bool onlyWindows = ask.OnlyWindows || (ask.Target >= 0 && ask.Target < pops && arguments[ask.Target]?.Number is 1 or 2); // EnvironmentVariableTarget.User and Machine
            foreach (string text in name.Texts)
            {
                foreach (string one in ask.Kind == Kind.Expanded ? Percent().Matches(text).Select(m => m.Groups["name"].Value) : [text])
                {
                    if (ask.Kind != Kind.Key || OfEnvironment().IsMatch(one))
                    {
                        (string, string, bool) found = (one, file, ask.Kind == Kind.Key);
                        shared.Found[found] = shared.Found.GetValueOrDefault(found, true) && onlyWindows;
                    }
                }
            }

            if (name.Argument is { } argument)
            {
                HandsOver(argument.Method, new Ask(ask.Kind, argument.Index, -1, onlyWindows));
            }

        }

        /// <summary>This method asks for what its caller says, so its callers are looked at, too.</summary>
        private void HandsOver(string method, Ask ask)
        {
            foreach (string key in InterfacesOf(method).Prepend(method))
            {
                if (!shared.Asks.TryGetValue(key, out Ask? known))
                {
                    shared.Asks[key] = ask;
                    shared.HasNews = true;
                }
                else if (known.OnlyWindows && !ask.OnlyWindows && known.Name == ask.Name)
                {
                    shared.Asks[key] = known with { OnlyWindows = false };
                    shared.HasNews = true;
                }
            }
        }

        /// <summary>The same method as its interfaces name it: that is what callers call.</summary>
        private IEnumerable<string> InterfacesOf(string method)
        {
            string[] parts = method.Split("::");
            TypeDefinitionHandle type = _reader.TypeDefinitions.FirstOrDefault(t => TypeOf(t) == parts[0]);
            return type.IsNil ? [] : _reader.GetTypeDefinition(type).GetInterfaceImplementations().Select(i => TypeOf(_reader.GetInterfaceImplementation(i).Interface)).Where(i => i.Length > 0).Select(i => $"{i}::{parts[1]}").ToList();
        }
    }

    [GeneratedRegex(@"%(?<name>[A-Za-z_][A-Za-z0-9_()]{1,100})%")]
    private static partial Regex Percent();

    /// <summary>Written as variables are, so it is no key of a settings file.</summary>
    [GeneratedRegex(@"^[A-Z][A-Z0-9]*(?:_[A-Z0-9]+)+$")]
    private static partial Regex OfEnvironment();
}
