// Call-graph walk over a built mod's IL: fails when a per-frame or per-hover root reaches forbidden work.
// Run by tools/check_hot_paths.py, which describes what it covers and what it cannot see.
//   HotPath <mod.dll> [--allow file.json] [--require processframe,live,hovertip,...]
// Exit 0 clean, 1 findings, 2 could not check.
using System.Collections.Immutable;
using System.Reflection;
using System.Reflection.Emit;
using System.Reflection.Metadata;
using System.Reflection.Metadata.Ecma335;
using System.Reflection.PortableExecutable;
using System.Text.Json;
using System.Text.RegularExpressions;

try { return new Gate(args).Run(); }
catch (Exception e)
{
    Console.WriteLine($"hot path gate: could not check: {e}");
    return 2;
}

/// <summary>Type names as text, which is all matching needs.</summary>
sealed class Names : ISignatureTypeProvider<string, object?>
{
    public static string Full(MetadataReader r, TypeDefinitionHandle h)
    {
        var t = r.GetTypeDefinition(h);
        if (!t.GetDeclaringType().IsNil) return Full(r, t.GetDeclaringType()) + "+" + r.GetString(t.Name);
        string ns = r.GetString(t.Namespace);
        return ns.Length == 0 ? r.GetString(t.Name) : ns + "." + r.GetString(t.Name);
    }

    public static string Full(MetadataReader r, TypeReferenceHandle h)
    {
        var t = r.GetTypeReference(h);
        if (t.ResolutionScope.Kind == HandleKind.TypeReference)
            return Full(r, (TypeReferenceHandle)t.ResolutionScope) + "+" + r.GetString(t.Name);
        string ns = r.GetString(t.Namespace);
        return ns.Length == 0 ? r.GetString(t.Name) : ns + "." + r.GetString(t.Name);
    }

    public string GetTypeFromDefinition(MetadataReader r, TypeDefinitionHandle h, byte k) => Full(r, h);
    public string GetTypeFromReference(MetadataReader r, TypeReferenceHandle h, byte k) => Full(r, h);
    public string GetTypeFromSpecification(MetadataReader r, object? c, TypeSpecificationHandle h, byte k) =>
        r.GetTypeSpecification(h).DecodeSignature(this, c);
    public string GetGenericInstantiation(string type, ImmutableArray<string> a) => type;
    public string GetPrimitiveType(PrimitiveTypeCode code) => code == PrimitiveTypeCode.Void ? "void" : "System." + code;
    public string GetSZArrayType(string e) => e + "[]";
    public string GetArrayType(string e, ArrayShape s) => e + "[]";
    public string GetByReferenceType(string e) => e;
    public string GetPointerType(string e) => e;
    public string GetPinnedType(string e) => e;
    public string GetModifiedType(string m, string u, bool required) => u;
    public string GetGenericMethodParameter(object? c, int i) => "!!" + i;
    public string GetGenericTypeParameter(object? c, int i) => "!" + i;
    public string GetFunctionPointerType(MethodSignature<string> s) => "fnptr";
}

sealed record Call(int Offset, string Type, string Name, int Def, bool Virtual);

sealed class Method
{
    public int Id;
    public string Type = "", Name = "", Pretty = "";
    public TypeDefinitionHandle Owner;
    public bool Static, Virtual, Abstract;
    public int Params;
    public string[] ParamNames = [];
    public List<Call> Calls = [];
    public List<(int Offset, int Target)> Ftns = [];
    public List<(int Offset, HashSet<Term> Receiver)> Invokes = [];
    public List<(int Offset, string Kind, HashSet<Term> Handler)> Registrations = [];
    public List<int> Extra = [];
}

/// <summary>Something a stack slot may hold: a method pointer's delegate, a variable that may hold one, or a marker.</summary>
readonly record struct Term(char Kind, int A, int B = 0);

sealed class Gate
{
    static readonly Dictionary<short, OpCode> Codes = typeof(OpCodes).GetFields(BindingFlags.Public | BindingFlags.Static)
        .Select(f => (OpCode)f.GetValue(null)!).ToDictionary(o => o.Value);

    readonly string _dll;
    readonly string? _allowPath;
    readonly string[] _require;
    readonly PEReader _pe;
    readonly MetadataReader _r;
    readonly Names _names = new();
    readonly Dictionary<int, Method> _methods = [];
    // Delegate flow: variable -> variables it flows into, and variable -> methods it may point at.
    readonly Dictionary<Term, HashSet<Term>> _flows = [];
    readonly Dictionary<Term, HashSet<int>> _points = [];
    readonly Dictionary<string, int> _fields = [];
    readonly List<(Method Caller, int Offset, HashSet<Term> Live)> _offers = [];

    public Gate(string[] args)
    {
        if (args.Length == 0) throw new ArgumentException("usage: HotPath <mod.dll> [--allow file] [--require kinds]");
        _dll = args[0];
        string? Option(string name) => Array.IndexOf(args, name) is var i and >= 0 ? args[i + 1] : null;
        _allowPath = Option("--allow");
        _require = Option("--require")?.Split(',') ?? [];
        _pe = new PEReader(File.OpenRead(_dll));
        _r = _pe.GetMetadataReader();
    }

    // ---- reading ----

    void Load()
    {
        foreach (var th in _r.TypeDefinitions)
        {
            var type = _r.GetTypeDefinition(th);
            string typeName = Names.Full(_r, th);
            foreach (var mh in type.GetMethods())
            {
                var def = _r.GetMethodDefinition(mh);
                var sig = def.DecodeSignature(_names, null);
                var m = new Method
                {
                    Id = MetadataTokens.GetRowNumber(mh), Type = typeName, Name = _r.GetString(def.Name), Owner = th,
                    Static = (def.Attributes & MethodAttributes.Static) != 0,
                    Virtual = (def.Attributes & MethodAttributes.Virtual) != 0,
                    Abstract = (def.Attributes & MethodAttributes.Abstract) != 0,
                    Params = sig.ParameterTypes.Length,
                };
                m.ParamNames = new string[m.Params];
                foreach (var ph in def.GetParameters())
                {
                    var p = _r.GetParameter(ph);
                    if (p.SequenceNumber > 0 && p.SequenceNumber <= m.Params) m.ParamNames[p.SequenceNumber - 1] = _r.GetString(p.Name);
                }
                m.Pretty = Pretty(typeName, m.Name);
                _methods[m.Id] = m;
            }
        }
        foreach (var m in _methods.Values)
        {
            var def = _r.GetMethodDefinition(MetadataTokens.MethodDefinitionHandle(m.Id));
            foreach (var ah in def.GetCustomAttributes())
            {
                var (name, blob) = Attribute(ah);
                if (!name.EndsWith("StateMachineAttribute") || SerializedType(blob) is not { } machine) continue;
                // The body of an async or iterator method is its state machine's MoveNext.
                m.Extra.AddRange(_methods.Values.Where(x => x.Name == "MoveNext" && x.Type == machine).Select(x => x.Id));
            }
            if (def.RelativeVirtualAddress != 0) Scan(m, _pe.GetMethodBody(def.RelativeVirtualAddress));
        }
    }

    /// <summary>"Ns.MapAdvicePatch+&lt;&gt;c__DisplayClass5_0" + "&lt;Offer&gt;g__Hold|2" reads MapAdvicePatch.Offer.Hold.</summary>
    static string Pretty(string type, string name)
    {
        var parts = type.Split('+').Where(p => !p.StartsWith('<')).Select(p => p[(p.LastIndexOf('.') + 1)..]).ToList();
        Match m;
        if ((m = Regex.Match(name, @"^<(.+?)>g__(.+?)\|")).Success) parts.AddRange([m.Groups[1].Value, m.Groups[2].Value]);
        else if ((m = Regex.Match(name, @"^<(.+?)>b__")).Success) parts.AddRange([m.Groups[1].Value, "lambda"]);
        else if (name == "MoveNext" && (m = Regex.Match(type, @"\+<(.+?)>d__")).Success) parts.Add(m.Groups[1].Value);
        else parts.Add(name);
        return string.Join('.', parts);
    }

    (string Type, BlobReader Blob) Attribute(CustomAttributeHandle h)
    {
        var a = _r.GetCustomAttribute(h);
        string type = "";
        if (a.Constructor.Kind == HandleKind.MemberReference)
            type = TypeName(_r.GetMemberReference((MemberReferenceHandle)a.Constructor).Parent);
        else if (a.Constructor.Kind == HandleKind.MethodDefinition)
            type = Names.Full(_r, _r.GetMethodDefinition((MethodDefinitionHandle)a.Constructor).GetDeclaringType());
        return (type, _r.GetBlobReader(a.Value));
    }

    /// <summary>The first fixed argument of an attribute when it is a typeof, as a metadata-style name.</summary>
    static string? SerializedType(BlobReader blob)
    {
        try
        {
            if (blob.ReadUInt16() != 1) return null;
            return blob.ReadSerializedString()?.Split(',')[0];
        }
        catch (BadImageFormatException) { return null; }
    }

    string TypeName(EntityHandle h) => h.Kind switch
    {
        HandleKind.TypeDefinition => Names.Full(_r, (TypeDefinitionHandle)h),
        HandleKind.TypeReference => Names.Full(_r, (TypeReferenceHandle)h),
        HandleKind.TypeSpecification => _r.GetTypeSpecification((TypeSpecificationHandle)h).DecodeSignature(_names, null),
        _ => "",
    };

    /// <summary>The method a call token names: its type and name, the mod's own method if it is one, and its shape.</summary>
    (string Type, string Name, int Def, int Params, bool HasThis, bool Returns) Target(int token)
    {
        var h = MetadataTokens.EntityHandle(token);
        if (h.Kind == HandleKind.MethodSpecification) h = _r.GetMethodSpecification((MethodSpecificationHandle)h).Method;
        if (h.Kind == HandleKind.MethodDefinition)
        {
            var m = _methods[MetadataTokens.GetRowNumber(h)];
            var s = _r.GetMethodDefinition((MethodDefinitionHandle)h).DecodeSignature(_names, null);
            return (m.Type, m.Name, m.Id, m.Params, !m.Static, s.ReturnType != "void");
        }
        var mr = _r.GetMemberReference((MemberReferenceHandle)h);
        var sig = mr.DecodeMethodSignature(_names, null);
        string type = TypeName(mr.Parent), name = _r.GetString(mr.Name);
        // A member of a generic type of our own arrives as a reference.
        int def = _methods.Values.FirstOrDefault(m => m.Type == type && m.Name == name && m.Params == sig.ParameterTypes.Length)?.Id ?? 0;
        return (type, name, def, sig.ParameterTypes.Length, sig.Header.IsInstance, sig.ReturnType != "void");
    }

    (string Type, string Name) Field(int token)
    {
        var h = MetadataTokens.EntityHandle(token);
        if (h.Kind == HandleKind.FieldDefinition)
        {
            var f = _r.GetFieldDefinition((FieldDefinitionHandle)h);
            return (Names.Full(_r, f.GetDeclaringType()), _r.GetString(f.Name));
        }
        var mr = _r.GetMemberReference((MemberReferenceHandle)h);
        return (TypeName(mr.Parent), _r.GetString(mr.Name));
    }

    Term FieldTerm(int token)
    {
        var (type, name) = Field(token);
        if (!_fields.TryGetValue(type + "::" + name, out int id)) _fields[type + "::" + name] = id = _fields.Count;
        return new Term('F', id);
    }

    void Flow(IEnumerable<Term> from, Term to)
    {
        foreach (var t in from)
        {
            if (t.Kind == 'M') Points(to).Add(t.A);
            else if (t.Kind != 'S')
            {
                if (!_flows.TryGetValue(t, out var set)) _flows[t] = set = [];
                set.Add(to);
            }
        }
    }

    HashSet<int> Points(Term t)
    {
        if (!_points.TryGetValue(t, out var set)) _points[t] = set = [];
        return set;
    }

    /// <summary>One pass over a body with a forward stack, enough for what the C# compiler emits.</summary>
    void Scan(Method m, MethodBodyBlock body)
    {
        var il = body.GetILReader();
        List<HashSet<Term>> stack = [];
        Dictionary<int, List<HashSet<Term>>> pending = [];
        bool reachable = true;

        HashSet<Term> Pop()
        {
            if (stack.Count == 0) return [];
            var top = stack[^1];
            stack.RemoveAt(stack.Count - 1);
            return top;
        }
        void Push(params Term[] terms) => stack.Add([.. terms]);
        List<HashSet<Term>> Copy(List<HashSet<Term>> s) => s.Select(x => new HashSet<Term>(x)).ToList();
        void Branch(int target)
        {
            if (!pending.TryGetValue(target, out var saved)) pending[target] = Copy(stack);
            else for (int i = 0; i < Math.Min(saved.Count, stack.Count); i++) saved[i].UnionWith(stack[i]);
        }
        Term Arg(int i) => !m.Static && i == 0 ? new Term('T', m.Id) : new Term('P', m.Id, i - (m.Static ? 0 : 1));

        foreach (var region in body.ExceptionRegions)
        {
            if (region.Kind == ExceptionRegionKind.Catch) pending.TryAdd(region.HandlerOffset, [new()]);
            if (region.Kind == ExceptionRegionKind.Filter)
            {
                pending.TryAdd(region.FilterOffset, [new()]);
                pending.TryAdd(region.HandlerOffset, [new()]);
            }
        }

        while (il.RemainingBytes > 0)
        {
            int at = il.Offset;
            if (pending.TryGetValue(at, out var saved))
            {
                if (!reachable || saved.Count != stack.Count) stack = Copy(saved);
                else for (int i = 0; i < stack.Count; i++) stack[i].UnionWith(saved[i]);
            }
            else if (!reachable) stack = [];
            reachable = true;

            int b = il.ReadByte();
            var op = Codes[unchecked((short)(b == 0xFE ? 0xFE00 | il.ReadByte() : b))];
            int operand = 0;
            int[] targets = [];
            switch (op.OperandType)
            {
                case OperandType.InlineNone: break;
                case OperandType.ShortInlineBrTarget: operand = il.ReadSByte(); targets = [il.Offset + operand]; break;
                case OperandType.InlineBrTarget: operand = il.ReadInt32(); targets = [il.Offset + operand]; break;
                case OperandType.ShortInlineI: case OperandType.ShortInlineVar: operand = il.ReadByte(); break;
                case OperandType.InlineVar: operand = il.ReadUInt16(); break;
                case OperandType.InlineI8: case OperandType.InlineR: il.ReadInt64(); break;
                case OperandType.InlineSwitch:
                    var deltas = new int[il.ReadInt32()];
                    for (int i = 0; i < deltas.Length; i++) deltas[i] = il.ReadInt32();
                    int end = il.Offset;
                    targets = deltas.Select(d => end + d).ToArray();
                    break;
                default: operand = il.ReadInt32(); break;
            }

            string name = op.Name!;
            if (name is "call" or "callvirt" or "newobj")
            {
                var t = Target(operand);
                var args = new HashSet<Term>[t.Params];
                for (int i = t.Params - 1; i >= 0; i--) args[i] = Pop();
                HashSet<Term>? self = t.HasThis && name != "newobj" ? Pop() : null;
                bool isDelegate = Regex.IsMatch(t.Type, @"^System\.(Action|Func|Predicate|Comparison|EventHandler|Converter)(`\d+)?$")
                    || (t.Def != 0 && IsDelegate(_methods[t.Def].Owner));

                if (name == "newobj" && t.Params == 2 && args[1].Any(x => x.Kind == 'M') && isDelegate)
                {
                    stack.Add(args[1]);
                    continue;
                }
                m.Calls.Add(new Call(at, t.Type, t.Name, t.Def, name == "callvirt"));
                if (isDelegate && t.Name == "Invoke") m.Invokes.Add((at, self ?? []));
                if (t.Def != 0 && !isDelegate)
                {
                    for (int i = 0; i < t.Params; i++) Flow(args[i], new Term('P', t.Def, i));
                    var callee = _methods[t.Def];
                    int live = Array.IndexOf(callee.ParamNames, "live");
                    if (callee.Name == "Offer" && callee.Pretty == "AdviceButton.Offer" && live >= 0)
                        _offers.Add((m, at, args[live]));
                }

                bool frame = args.Any(a => a.Any(x => x.Kind == 'S'));
                if (t.Name is "add_ProcessFrame" or "add_PhysicsFrame") m.Registrations.Add((at, "processframe", args[0]));
                else if (t.Name == "add_Draw") m.Registrations.Add((at, "draw", args[0]));
                // A window's focus is the app gaining focus, an event; a control's focus is the controller's hover.
                else if (t.Name == "add_MouseEntered" || t.Name == "add_FocusEntered" && t.Type != "Godot.Window")
                    m.Registrations.Add((at, "hover", args[0]));
                else if (t.Name == "Connect" && frame && args.Length > 1) m.Registrations.Add((at, "processframe", args[1]));
                else if (t.Name == "ToSignal" && frame) m.Registrations.Add((at, "processframe", [new Term('M', m.Id)]));

                if (name == "newobj") Push();
                else if (t.Returns)
                {
                    if (t.Type == "Godot.Callable" && t.Name == "From" && args.Length == 1) stack.Add(args[0]);
                    else if (t.Name == "get_ProcessFrame" || t.Name == "get_PhysicsFrame") Push(new Term('S', 0));
                    else if (t.Def != 0) Push(new Term('R', t.Def));
                    else Push();
                }
                continue;
            }

            switch (name)
            {
                case "ldftn": case "ldvirtftn":
                {
                    if (name == "ldvirtftn") Pop();
                    var t = Target(operand);
                    if (t.Def != 0) { m.Ftns.Add((at, t.Def)); Push(new Term('M', t.Def)); }
                    else { m.Calls.Add(new Call(at, t.Type, t.Name, 0, false)); Push(); }
                    break;
                }
                case "ldstr":
                    var text = _r.GetUserString(MetadataTokens.UserStringHandle(operand & 0xFFFFFF));
                    if (text is "process_frame" or "ProcessFrame" or "physics_frame") Push(new Term('S', 0));
                    else Push();
                    break;
                case "ldarg.0": case "ldarg.1": case "ldarg.2": case "ldarg.3": stack.Add([Arg(name[^1] - '0')]); break;
                case "ldarg.s": case "ldarg": case "ldarga.s": case "ldarga": stack.Add([Arg(operand)]); break;
                case "starg.s": case "starg": Flow(Pop(), Arg(operand)); break;
                case "ldloc.0": case "ldloc.1": case "ldloc.2": case "ldloc.3": Push(new Term('L', m.Id, name[^1] - '0')); break;
                case "ldloc.s": case "ldloc": case "ldloca.s": case "ldloca": Push(new Term('L', m.Id, operand)); break;
                case "stloc.0": case "stloc.1": case "stloc.2": case "stloc.3": Flow(Pop(), new Term('L', m.Id, name[^1] - '0')); break;
                case "stloc.s": case "stloc": Flow(Pop(), new Term('L', m.Id, operand)); break;
                case "ldfld": case "ldflda": case "ldsfld": case "ldsflda":
                {
                    if (name is "ldfld" or "ldflda") Pop();
                    var (_, field) = Field(operand);
                    if (field is "ProcessFrame" or "PhysicsFrame") Push(new Term('S', 0));
                    else Push(FieldTerm(operand));
                    break;
                }
                case "stfld": case "stsfld":
                    Flow(Pop(), FieldTerm(operand));
                    if (name == "stfld") Pop();
                    break;
                case "dup":
                    var top = Pop();
                    stack.Add(top);
                    stack.Add([.. top]);
                    break;
                case "ret":
                    if (stack.Count > 0) Flow(Pop(), new Term('R', m.Id));
                    reachable = false;
                    break;
                case "castclass": case "isinst": case "box": case "unbox.any": break;
                default:
                    for (int i = Count(op.StackBehaviourPop); i > 0; i--) Pop();
                    for (int i = Count(op.StackBehaviourPush); i > 0; i--) Push();
                    break;
            }
            foreach (int target in targets) Branch(target);
            if (op.FlowControl is FlowControl.Branch or FlowControl.Throw || name is "endfinally" or "endfilter") reachable = false;
        }
    }

    static int Count(StackBehaviour s) => s is StackBehaviour.Pop0 or StackBehaviour.Push0 or StackBehaviour.Varpop or StackBehaviour.Varpush
        ? 0 : s.ToString().Split('_').Length;

    bool IsDelegate(TypeDefinitionHandle h)
    {
        var b = _r.GetTypeDefinition(h).BaseType;
        return !b.IsNil && TypeName(b) == "System.MulticastDelegate";
    }

    void Solve()
    {
        var work = new Queue<Term>(_points.Keys);
        while (work.TryDequeue(out var from))
        {
            if (!_flows.TryGetValue(from, out var tos)) continue;
            foreach (var to in tos)
            {
                var set = Points(to);
                int before = set.Count;
                set.UnionWith(_points[from]);
                if (set.Count != before) work.Enqueue(to);
            }
        }
    }

    IEnumerable<int> Resolve(HashSet<Term> terms) => terms.SelectMany(t =>
        t.Kind == 'M' ? [t.A] : _points.TryGetValue(t, out var s) ? (IEnumerable<int>)s : []).Distinct();

    // ---- the graph ----

    /// <summary>The type and everything of ours it derives from or implements.</summary>
    HashSet<string> Ancestors(TypeDefinitionHandle h)
    {
        HashSet<string> found = [];
        void Walk(EntityHandle e)
        {
            if (e.IsNil || !found.Add(TypeName(e)) || e.Kind != HandleKind.TypeDefinition) return;
            var t = _r.GetTypeDefinition((TypeDefinitionHandle)e);
            Walk(t.BaseType);
            foreach (var i in t.GetInterfaceImplementations()) Walk(_r.GetInterfaceImplementation(i).Interface);
        }
        Walk(h);
        return found;
    }

    Dictionary<int, List<int>> _edges = [];
    Dictionary<int, List<(string Api, int Offset)>> _sinks = [];

    void Build()
    {
        var ancestors = _methods.Values.Select(m => m.Owner).Distinct().ToDictionary(o => o, Ancestors);
        foreach (var m in _methods.Values)
        {
            List<int> edges = [.. m.Extra, .. m.Ftns.Select(f => f.Target)];
            List<(string, int)> sinks = [];
            foreach (var c in m.Calls)
            {
                if (Forbidden(c.Type, c.Name) is { } api) { sinks.Add((api, c.Offset)); continue; }
                if (c.Def == 0) continue;
                edges.Add(c.Def);
                var callee = _methods[c.Def];
                if (c.Virtual && callee.Virtual)
                    edges.AddRange(_methods.Values.Where(o => o.Id != callee.Id && o.Virtual && o.Params == callee.Params &&
                        (o.Name == callee.Name || o.Name.EndsWith("." + callee.Name)) && ancestors[o.Owner].Contains(callee.Type)).Select(o => o.Id));
            }
            foreach (var (_, receiver) in m.Invokes) edges.AddRange(Resolve(receiver));
            _edges[m.Id] = edges.Distinct().Where(e => !IsForbiddenOwn(_methods[e])).ToList();
            _sinks[m.Id] = sinks;
        }
    }

    bool IsForbiddenOwn(Method m) => Forbidden(m.Type, m.Name) != null;

    static string? Forbidden(string type, string name)
    {
        string simple = type[(type.LastIndexOf('.') + 1)..];
        string shown = $"{simple}.{name}";
        if (type is "System.IO.File" or "System.IO.Directory" or "System.IO.FileInfo" or "System.IO.DirectoryInfo"
            or "System.IO.FileStream" or "Godot.FileAccess" or "Godot.DirAccess") return "file: " + shown;
        if (type is "System.IO.StreamReader" or "System.IO.StreamWriter" && name == ".ctor") return "file: " + shown;
        if (simple == "ModFiles") return "file: " + shown;
        if (type.StartsWith("HarmonyLib.Traverse") || type == "HarmonyLib.AccessTools") return "reflection: " + shown;
        if (type.StartsWith("System.Reflection.") && Regex.IsMatch(name, "^(Get(Field|Method|Property|Member|Constructor|Event|Type|RuntimeField|RuntimeMethod|RuntimeProperty)|Load)")
            || type is "System.Type" or "System.Reflection.RuntimeReflectionExtensions" &&
               Regex.IsMatch(name, "^GetR?u?n?t?i?m?e?(Field|Method|Propert|Member|Constructor|Event|NestedType)")) return "reflection: " + shown;
        if (type.EndsWith(".NMerchantInventory") && name == "GetAllSlots") return "search: " + shown;
        if (type.StartsWith("Godot.") && Regex.IsMatch(name, "^(GetNode|FindChild|GetChildren)")) return "search: " + shown;
        if (type is "System.Text.Json.Nodes.JsonNode" or "System.Text.Json.JsonDocument" && name.StartsWith("Parse")
            || type == "System.Text.Json.JsonSerializer") return "json: " + shown;
        return null;
    }

    // ---- roots, walk, report ----

    List<(string Kind, int Method)> Roots(List<string> failures)
    {
        List<(string, int)> roots = [];
        foreach (var m in _methods.Values)
        {
            foreach (var (offset, kind, handler) in m.Registrations)
            {
                var found = Resolve(handler).ToList();
                if (found.Count == 0) failures.Add($"UNRESOLVED ROOT: {kind} handler added in {m.Pretty}{Where(m.Id, offset)} can't be traced to a method");
                roots.AddRange(found.Select(f => (kind, f)));
            }
            if (m.Virtual && m.Name is "_Process" or "_PhysicsProcess" or "_Draw") roots.Add((m.Name, m.Id));
        }
        foreach (var (caller, offset, live) in _offers)
        {
            var found = Resolve(live).ToList();
            // A wrapper passing its own live argument on resolves through its callers.
            if (found.Count == 0) failures.Add($"UNRESOLVED ROOT: the live argument of Offer in {caller.Pretty}{Where(caller.Id, offset)} can't be traced to a method");
            roots.AddRange(found.Select(f => ("live", f)));
        }
        foreach (var th in _r.TypeDefinitions)
        {
            var type = _r.GetTypeDefinition(th);
            bool Hover(CustomAttributeHandleCollection attributes) => attributes.Select(Attribute).Any(a =>
                a.Type == "HarmonyLib.HarmonyPatch" && SerializedType(a.Blob) is { } patched && patched.Contains("HoverTip"));
            bool whole = Hover(type.GetCustomAttributes());
            foreach (var mh in type.GetMethods())
            {
                var def = _r.GetMethodDefinition(mh);
                var m = _methods[MetadataTokens.GetRowNumber(mh)];
                var own = def.GetCustomAttributes().Select(a => Attribute(a).Type).ToList();
                bool patch = m.Name is "Prefix" or "Postfix" or "Finalizer" ||
                             own.Any(a => a is "HarmonyLib.HarmonyPrefix" or "HarmonyLib.HarmonyPostfix" or "HarmonyLib.HarmonyFinalizer");
                if (patch && (whole || Hover(def.GetCustomAttributes()))) roots.Add(("hovertip", m.Id));
            }
        }
        return roots.Distinct().ToList();
    }

    MetadataReaderProvider? _pdbProvider;
    bool _pdbTried;

    /// <summary>" (File.cs:12)" from the debug information, or nothing without it.</summary>
    string Where(int method, int offset)
    {
        if (!_pdbTried)
        {
            _pdbTried = true;
            _pe.TryOpenAssociatedPortablePdb(_dll, p => File.Exists(p) ? File.OpenRead(p) : null, out _pdbProvider, out _);
        }
        if (_pdbProvider == null) return "";
        var pdb = _pdbProvider.GetMetadataReader();
        var info = pdb.GetMethodDebugInformation(MetadataTokens.MethodDebugInformationHandle(method));
        if (info.SequencePointsBlob.IsNil) return "";
        SequencePoint? best = null;
        foreach (var p in info.GetSequencePoints())
            if (!p.IsHidden && p.Offset <= offset) best = p;
        if (best is not { } point) return "";
        string file = pdb.GetString(pdb.GetDocument(point.Document).Name);
        return $" ({file[(file.LastIndexOfAny(['/', '\\']) + 1)..]}:{point.StartLine})";
    }

    sealed record Allow(string From, string To, string Reason);

    public int Run()
    {
        Load();
        Solve();
        Build();
        List<string> failures = [];
        var roots = Roots(failures);

        List<Allow> allow = [];
        if (_allowPath != null)
            allow = JsonSerializer.Deserialize<List<Allow>>(File.ReadAllText(_allowPath),
                new JsonSerializerOptions { PropertyNameCaseInsensitive = true })!;
        foreach (var a in allow)
            if (string.IsNullOrWhiteSpace(a.Reason)) failures.Add($"NO REASON: allowlist {a.From} -> {a.To}");
        HashSet<Allow> used = [];
        bool Allowed(int from, string to)
        {
            var match = allow.Where(a => a.From == _methods[from].Pretty && a.To == to && !string.IsNullOrWhiteSpace(a.Reason)).ToList();
            used.UnionWith(match);
            return match.Count > 0;
        }

        // One report per place that does forbidden work, with the shortest chain and every root that reaches it.
        Dictionary<(int Method, string Api), (List<string> Chain, int Offset, List<string> Roots)> hits = [];
        List<string> rootLines = [];
        foreach (var (kind, root) in roots.OrderBy(r => _methods[r.Method].Pretty, StringComparer.Ordinal).ThenBy(r => r.Kind))
        {
            Dictionary<int, int> parent = new() { [root] = 0 };
            Queue<int> queue = new([root]);
            int delegates = 0, external = 0, found = 0;
            while (queue.TryDequeue(out int id))
            {
                var m = _methods[id];
                delegates += m.Invokes.Count(i => !Resolve(i.Receiver).Any());
                external += m.Calls.Count(c => c.Virtual && c.Def == 0 && Forbidden(c.Type, c.Name) == null && c.Name != "Invoke");
                foreach (var (api, offset) in _sinks[id].DistinctBy(s => s.Api))
                {
                    if (Allowed(id, api)) continue;
                    found++;
                    List<int> chain = [];
                    for (int at = id; at != 0; at = parent[at]) chain.Add(at);
                    chain.Reverse();
                    var names = chain.Select(c => _methods[c].Pretty).ToList();
                    string label = $"{kind} {_methods[root].Pretty}";
                    if (!hits.TryGetValue((id, api), out var hit)) hits[(id, api)] = (names, offset, [label]);
                    else
                    {
                        if (!hit.Roots.Contains(label)) hit.Roots.Add(label);
                        if (names.Count < hit.Chain.Count) hits[(id, api)] = (names, offset, hit.Roots);
                    }
                }
                foreach (int next in _edges[id])
                    if (!parent.ContainsKey(next) && !Allowed(id, _methods[next].Pretty))
                    {
                        parent[next] = id;
                        queue.Enqueue(next);
                    }
            }
            rootLines.Add($"  {kind,-12} {_methods[root].Pretty}{Where(root, 0)}: {parent.Count} methods, {found} forbidden, " +
                          $"unresolved: {delegates} delegate, {external} virtual into game or library code");
        }

        foreach (var a in allow.Except(used))
            if (!string.IsNullOrWhiteSpace(a.Reason)) failures.Add($"STALE ALLOWLIST: {a.From} -> {a.To} matches nothing on a hot path");
        foreach (string kind in _require)
            if (roots.All(r => r.Kind != kind)) failures.Add($"NO ROOTS: no {kind} root found, so that kind of path was not checked");

        Console.WriteLine($"roots ({roots.Count}):");
        rootLines.ForEach(Console.WriteLine);
        foreach (var ((method, api), hit) in hits.OrderBy(h => _methods[h.Key.Method].Pretty, StringComparer.Ordinal).ThenBy(h => h.Key.Api))
            failures.Add($"FORBIDDEN {api} in {_methods[method].Pretty}{Where(method, hit.Offset)}\n" +
                         $"    chain: {string.Join(" -> ", hit.Chain)}\n" +
                         $"    from: {string.Join("; ", hit.Roots)}");
        failures.ForEach(Console.WriteLine);
        Console.WriteLine("hot path gate: " + (failures.Count > 0 ? $"FAILED, {failures.Count} problem(s)" : "ok"));
        return failures.Count > 0 ? 1 : 0;
    }
}
