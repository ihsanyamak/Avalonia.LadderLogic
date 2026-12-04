using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text.Json;
using LadderLogic.Core.Ast;

namespace LadderLogic.Core.Execution;

public sealed class LadderTimerState
{
    public DateTimeOffset? StartTimeUtc { get; set; }
    public bool IsRunning { get; set; }
    public double ElapsedSeconds { get; set; }
    public bool PreviousIn { get; set; }
    public bool OutputQ { get; set; }
}

/// <summary>
/// Persistent scan-to-scan memory, edge detector state, timer accumulators, and counter values.
/// </summary>
public sealed class LadderExecutionContext
{
    public Dictionary<string, object> Memory { get; } = new(StringComparer.OrdinalIgnoreCase);
    public Dictionary<string, bool> EdgeStates { get; } = new(StringComparer.OrdinalIgnoreCase);
    public Dictionary<string, LadderTimerState> TimerStates { get; } = new(StringComparer.OrdinalIgnoreCase);
    public Dictionary<string, int> CounterStates { get; } = new(StringComparer.OrdinalIgnoreCase);
    public Dictionary<string, bool> CounterEdgeStates { get; } = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Optional external tag resolver (e.g., S7/Modbus PLC tag reader). Falls back to <see cref="Memory"/>.</summary>
    public Func<string, object?>? TagResolver { get; set; }

    /// <summary>Optional output callback invoked whenever a coil writes a new boolean state.</summary>
    public Action<LadderCoilNode, bool>? CoilWritten { get; set; }

    public bool GetBool(string tagName) =>
        Memory.TryGetValue(tagName, out var v) && ToBool(v);

    public double GetDouble(string tagName) =>
        Memory.TryGetValue(tagName, out var v) ? ToDouble(v) : 0.0;

    public void SetValue(string tagName, object value) => Memory[tagName] = value;

    public void Reset()
    {
        Memory.Clear();
        EdgeStates.Clear();
        TimerStates.Clear();
        CounterStates.Clear();
        CounterEdgeStates.Clear();
    }

    internal static bool ToBool(object? val) => val switch
    {
        null => false,
        bool b => b,
        int i => i != 0,
        long l => l != 0,
        double d => Math.Abs(d) > 1e-9,
        float f => Math.Abs(f) > 1e-6f,
        string s => s.Equals("true", StringComparison.OrdinalIgnoreCase) || s == "1",
        JsonElement je => je.ValueKind switch
        {
            JsonValueKind.True => true,
            JsonValueKind.False => false,
            JsonValueKind.Number => je.TryGetDouble(out var d) && Math.Abs(d) > 1e-9,
            JsonValueKind.String => ToBool(je.GetString()),
            _ => false
        },
        _ => false
    };

    internal static double ToDouble(object? val) => val switch
    {
        null => 0.0,
        bool b => b ? 1.0 : 0.0,
        byte b => b,
        short s => s,
        ushort u => u,
        int i => i,
        uint u => u,
        long l => l,
        float f => f,
        double d => d,
        decimal m => (double)m,
        string s when double.TryParse(s, NumberStyles.Any, CultureInfo.InvariantCulture, out var parsed) => parsed,
        JsonElement je => je.ValueKind switch
        {
            JsonValueKind.Number => je.TryGetDouble(out var d) ? d : 0.0,
            JsonValueKind.True => 1.0,
            JsonValueKind.False => 0.0,
            JsonValueKind.String => ToDouble(je.GetString()),
            _ => 0.0
        },
        _ => 0.0
    };
}

/// <summary>
/// IEC 61131-3 PLC Ladder Logic scan-cycle execution engine.
/// Evaluates rungs sequentially from left power rail (<c>true</c>) to right coils.
/// </summary>
public sealed class LadderExecutionEngine
{
    private readonly TimeProvider _timeProvider;

    public LadderExecutionEngine(TimeProvider? timeProvider = null)
    {
        _timeProvider = timeProvider ?? TimeProvider.System;
    }

    /// <summary>Executes one full PLC scan cycle across all rungs in <paramref name="program"/>.</summary>
    public void ExecuteScanCycle(LadderProgram program, LadderExecutionContext context)
    {
        ArgumentNullException.ThrowIfNull(program);
        ArgumentNullException.ThrowIfNull(context);

        foreach (var kv in program.InitialMemory)
        {
            if (!context.Memory.ContainsKey(kv.Key))
                context.Memory[kv.Key] = UnwrapJsonValue(kv.Value);
        }

        foreach (var rung in program.Rungs)
            ExecuteSeries(rung.Nodes, powerIn: true, context);
    }

    private static object UnwrapJsonValue(object value) => value is JsonElement je
        ? je.ValueKind switch
        {
            JsonValueKind.True => true,
            JsonValueKind.False => false,
            JsonValueKind.Number when je.TryGetDouble(out var d) => d,
            JsonValueKind.String => je.GetString() ?? string.Empty,
            _ => value
        }
        : value;

    private bool ExecuteSeries(List<LadderNode> nodes, bool powerIn, LadderExecutionContext ctx)
    {
        bool power = powerIn;
        foreach (var node in nodes)
        {
            node.HasPowerIn = power;
            power = node switch
            {
                LadderContactNode contact => EvaluateContact(contact, power, ctx),
                LadderParallelBranchNode parallel => EvaluateParallel(parallel, power, ctx),
                LadderFunctionBlockNode fb => EvaluateFunctionBlock(fb, power, ctx),
                LadderCoilNode coil => EvaluateCoil(coil, power, ctx),
                _ => power
            };
            node.HasPowerOut = power;
        }
        return power;
    }

    private bool EvaluateContact(LadderContactNode contact, bool powerIn, LadderExecutionContext ctx)
    {
        var rawValue = ResolveTag(contact.TagName, ctx);
        contact.CurrentValue = rawValue;
        bool current = LadderExecutionContext.ToBool(rawValue);

        bool closed;
        switch (contact.ContactType)
        {
            case ContactType.NO:
                closed = current;
                break;
            case ContactType.NC:
                closed = !current;
                break;
            case ContactType.Rising:
                ctx.EdgeStates.TryGetValue(contact.Id, out var prevR);
                closed = current && !prevR;
                ctx.EdgeStates[contact.Id] = current;
                break;
            case ContactType.Falling:
                ctx.EdgeStates.TryGetValue(contact.Id, out var prevF);
                closed = !current && prevF;
                ctx.EdgeStates[contact.Id] = current;
                break;
            default:
                closed = false;
                break;
        }

        contact.IsClosed = closed;
        return powerIn && closed;
    }

    private bool EvaluateParallel(LadderParallelBranchNode parallel, bool powerIn, LadderExecutionContext ctx)
    {
        bool anyOut = false;
        foreach (var branch in parallel.Branches)
        {
            branch.HasPowerOut = ExecuteSeries(branch.Nodes, powerIn, ctx);
            if (branch.HasPowerOut)
                anyOut = true;
        }
        return anyOut;
    }

    private bool EvaluateCoil(LadderCoilNode coil, bool powerIn, LadderExecutionContext ctx)
    {
        bool? targetState = null;
        switch (coil.CoilType)
        {
            case CoilType.Normal:
                targetState = powerIn;
                coil.IsEnergized = powerIn;
                break;
            case CoilType.Inverted:
                targetState = !powerIn;
                coil.IsEnergized = !powerIn;
                break;
            case CoilType.Set:
                if (powerIn) targetState = true;
                coil.IsEnergized = powerIn || LadderExecutionContext.ToBool(ResolveTag(coil.TagName, ctx));
                break;
            case CoilType.Reset:
                if (powerIn) targetState = false;
                coil.IsEnergized = powerIn;
                break;
        }

        if (targetState.HasValue && !string.IsNullOrWhiteSpace(coil.TagName))
        {
            bool hadPrev = ctx.Memory.TryGetValue(coil.TagName, out var prevRaw);
            bool prevBool = hadPrev && LadderExecutionContext.ToBool(prevRaw);
            ctx.Memory[coil.TagName] = targetState.Value;

            if (!hadPrev || prevBool != targetState.Value)
                ctx.CoilWritten?.Invoke(coil, targetState.Value);
        }

        return powerIn;
    }

    private bool EvaluateFunctionBlock(LadderFunctionBlockNode fb, bool powerIn, LadderExecutionContext ctx) =>
        fb.BlockType switch
        {
            FunctionBlockType.TON => EvaluateTon(fb, powerIn, ctx),
            FunctionBlockType.TOF => EvaluateTof(fb, powerIn, ctx),
            FunctionBlockType.TP => EvaluateTp(fb, powerIn, ctx),
            FunctionBlockType.CTU => EvaluateCounter(fb, powerIn, isUp: true, ctx),
            FunctionBlockType.CTD => EvaluateCounter(fb, powerIn, isUp: false, ctx),
            FunctionBlockType.CMP => EvaluateComparator(fb, powerIn, ctx),
            FunctionBlockType.ADD or FunctionBlockType.SUB or FunctionBlockType.MUL or FunctionBlockType.DIV or FunctionBlockType.MOV
                => EvaluateMath(fb, powerIn, ctx),
            _ => powerIn
        };

    private bool EvaluateTon(LadderFunctionBlockNode fb, bool powerIn, LadderExecutionContext ctx)
    {
        var state = GetTimerState(fb, ctx);
        double pt = Math.Max(0.0, ResolvePinDouble(fb, "PT", ctx));
        var now = _timeProvider.GetUtcNow();

        if (powerIn)
        {
            if (!state.IsRunning)
            {
                state.IsRunning = true;
                state.StartTimeUtc = now;
            }
            state.ElapsedSeconds = Math.Min(pt, (now - state.StartTimeUtc!.Value).TotalSeconds);
            state.OutputQ = state.ElapsedSeconds >= pt;
        }
        else
        {
            state.IsRunning = false;
            state.StartTimeUtc = null;
            state.ElapsedSeconds = 0;
            state.OutputQ = false;
        }

        state.PreviousIn = powerIn;
        fb.ElapsedSeconds = state.ElapsedSeconds;
        WriteOptionalPin(fb, "ET", state.ElapsedSeconds, ctx);
        return state.OutputQ;
    }

    private bool EvaluateTof(LadderFunctionBlockNode fb, bool powerIn, LadderExecutionContext ctx)
    {
        var state = GetTimerState(fb, ctx);
        double pt = Math.Max(0.0, ResolvePinDouble(fb, "PT", ctx));
        var now = _timeProvider.GetUtcNow();

        if (powerIn)
        {
            state.IsRunning = false;
            state.StartTimeUtc = null;
            state.ElapsedSeconds = 0;
            state.OutputQ = true;
        }
        else
        {
            if (state.PreviousIn && !state.IsRunning)
            {
                state.IsRunning = true;
                state.StartTimeUtc = now;
                state.OutputQ = pt > 0;
            }

            if (state.IsRunning)
            {
                state.ElapsedSeconds = Math.Min(pt, (now - state.StartTimeUtc!.Value).TotalSeconds);
                if (state.ElapsedSeconds >= pt)
                {
                    state.OutputQ = false;
                    state.IsRunning = false;
                }
            }
        }

        state.PreviousIn = powerIn;
        fb.ElapsedSeconds = state.ElapsedSeconds;
        WriteOptionalPin(fb, "ET", state.ElapsedSeconds, ctx);
        return state.OutputQ;
    }

    private bool EvaluateTp(LadderFunctionBlockNode fb, bool powerIn, LadderExecutionContext ctx)
    {
        var state = GetTimerState(fb, ctx);
        double pt = Math.Max(0.0, ResolvePinDouble(fb, "PT", ctx));
        var now = _timeProvider.GetUtcNow();

        if (powerIn && !state.PreviousIn && !state.IsRunning && pt > 0)
        {
            state.IsRunning = true;
            state.StartTimeUtc = now;
            state.OutputQ = true;
        }

        if (state.IsRunning)
        {
            state.ElapsedSeconds = Math.Min(pt, (now - state.StartTimeUtc!.Value).TotalSeconds);
            if (state.ElapsedSeconds >= pt)
            {
                state.IsRunning = false;
                state.OutputQ = false;
            }
        }

        // IEC 61131-3 TP: ET resets immediately to 0 as soon as pulse is not running and IN is false
        if (!state.IsRunning && !powerIn)
            state.ElapsedSeconds = 0;

        state.PreviousIn = powerIn;
        fb.ElapsedSeconds = state.ElapsedSeconds;
        WriteOptionalPin(fb, "ET", state.ElapsedSeconds, ctx);
        return state.OutputQ;
    }

    private bool EvaluateCounter(LadderFunctionBlockNode fb, bool powerIn, bool isUp, LadderExecutionContext ctx)
    {
        string key = string.IsNullOrWhiteSpace(fb.InstanceName) ? fb.Id : fb.InstanceName;
        int pv = (int)Math.Round(ResolvePinDouble(fb, "PV", ctx));
        bool resetOrLoad = isUp
            ? ResolvePinBool(fb, "R", ctx)
            : (fb.GetPin("LD") is not null ? ResolvePinBool(fb, "LD", ctx) : ResolvePinBool(fb, "R", ctx));

        ctx.CounterStates.TryGetValue(key, out int cv);
        ctx.CounterEdgeStates.TryGetValue(key, out bool prevIn);

        if (resetOrLoad)
        {
            cv = isUp ? 0 : Math.Max(0, pv);
        }
        else if (powerIn && !prevIn)
        {
            cv = isUp
                ? (cv < int.MaxValue ? cv + 1 : int.MaxValue)
                : Math.Max(0, cv - 1);
        }

        ctx.CounterStates[key] = cv;
        ctx.CounterEdgeStates[key] = powerIn;
        fb.CurrentCount = cv;
        WriteOptionalPin(fb, "CV", cv, ctx);

        return isUp ? cv >= pv : cv <= 0;
    }

    private bool EvaluateComparator(LadderFunctionBlockNode fb, bool powerIn, LadderExecutionContext ctx)
    {
        if (!powerIn) return false;
        double in1 = ResolvePinDouble(fb, "IN1", ctx);
        double in2 = ResolvePinDouble(fb, "IN2", ctx);
        fb.EvaluatedNumericResult = in1;

        return fb.Operator switch
        {
            "==" or "=" => Math.Abs(in1 - in2) < 1e-9,
            "!=" or "<>" => Math.Abs(in1 - in2) >= 1e-9,
            ">" => in1 > in2,
            "<" => in1 < in2,
            ">=" => in1 >= in2,
            "<=" => in1 <= in2,
            _ => false
        };
    }

    private bool EvaluateMath(LadderFunctionBlockNode fb, bool powerIn, LadderExecutionContext ctx)
    {
        if (!powerIn) return false;
        double in1 = ResolvePinDouble(fb, "IN1", ctx);
        double in2 = ResolvePinDouble(fb, "IN2", ctx);

        double result = fb.BlockType switch
        {
            FunctionBlockType.ADD => in1 + in2,
            FunctionBlockType.SUB => in1 - in2,
            FunctionBlockType.MUL => in1 * in2,
            FunctionBlockType.DIV => Math.Abs(in2) > 1e-12 ? in1 / in2 : 0.0,
            FunctionBlockType.MOV => in1,
            _ => 0.0
        };

        fb.EvaluatedNumericResult = result;
        WriteOptionalPin(fb, "OUT", result, ctx);
        return true;
    }

    private static LadderTimerState GetTimerState(LadderFunctionBlockNode fb, LadderExecutionContext ctx)
    {
        string key = string.IsNullOrWhiteSpace(fb.InstanceName) ? fb.Id : fb.InstanceName;
        if (!ctx.TimerStates.TryGetValue(key, out var state))
        {
            state = new LadderTimerState();
            ctx.TimerStates[key] = state;
        }
        return state;
    }

    private static object? ResolveTag(string tagName, LadderExecutionContext ctx)
    {
        if (string.IsNullOrWhiteSpace(tagName)) return null;
        if (ctx.TagResolver is not null)
        {
            var ext = ctx.TagResolver(tagName);
            if (ext is not null) return ext;
        }
        return ctx.Memory.TryGetValue(tagName, out var mem) ? mem : null;
    }

    private static double ResolvePinDouble(LadderFunctionBlockNode fb, string pinName, LadderExecutionContext ctx)
    {
        var pin = fb.GetPin(pinName);
        if (pin is null) return 0.0;
        if (!string.IsNullOrWhiteSpace(pin.TagName))
            return LadderExecutionContext.ToDouble(ResolveTag(pin.TagName, ctx));
        return pin.LiteralValue ?? 0.0;
    }

    private static bool ResolvePinBool(LadderFunctionBlockNode fb, string pinName, LadderExecutionContext ctx)
    {
        var pin = fb.GetPin(pinName);
        if (pin is null) return false;
        if (!string.IsNullOrWhiteSpace(pin.TagName))
            return LadderExecutionContext.ToBool(ResolveTag(pin.TagName, ctx));
        return pin.LiteralValue.HasValue && Math.Abs(pin.LiteralValue.Value) > 1e-9;
    }

    private static void WriteOptionalPin(LadderFunctionBlockNode fb, string pinName, object value, LadderExecutionContext ctx)
    {
        var pin = fb.GetPin(pinName);
        if (pin is not null && !string.IsNullOrWhiteSpace(pin.TagName))
            ctx.Memory[pin.TagName] = value;
    }
}
