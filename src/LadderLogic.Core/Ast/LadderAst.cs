using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace LadderLogic.Core.Ast;

/// <summary>
/// Base class for all IEC 61131-3 Ladder Diagram AST nodes.
/// </summary>
[JsonPolymorphic(TypeDiscriminatorPropertyName = "$nodeType")]
[JsonDerivedType(typeof(LadderContactNode), "Contact")]
[JsonDerivedType(typeof(LadderParallelBranchNode), "ParallelBranch")]
[JsonDerivedType(typeof(LadderFunctionBlockNode), "FunctionBlock")]
[JsonDerivedType(typeof(LadderCoilNode), "Coil")]
public abstract class LadderNode
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public string? Comment { get; set; }

    /// <summary>Live power flowing into the left side of this node during the latest scan cycle.</summary>
    [JsonIgnore]
    public bool HasPowerIn { get; set; }

    /// <summary>Live power flowing out of the right side of this node during the latest scan cycle.</summary>
    [JsonIgnore]
    public bool HasPowerOut { get; set; }
}

public enum ContactType
{
    NO,
    NC,
    Rising,
    Falling
}

public enum CoilType
{
    Normal,
    Inverted,
    Set,
    Reset
}

public enum FunctionBlockType
{
    TON,
    TOF,
    TP,
    CTU,
    CTD,
    CMP,
    ADD,
    SUB,
    MUL,
    DIV,
    MOV
}

/// <summary>
/// Contact element: NO (--| |--), NC (--|/|--), Rising Edge (--|P|--), Falling Edge (--|N|--).
/// </summary>
public sealed class LadderContactNode : LadderNode
{
    public ContactType ContactType { get; set; } = ContactType.NO;
    public string TagName { get; set; } = string.Empty;

    [JsonIgnore]
    public bool IsClosed { get; set; }

    [JsonIgnore]
    public object? CurrentValue { get; set; }
}

/// <summary>
/// Output coil element: Normal --( )--, Inverted --(/)--, Set/Latch --(S)--, Reset/Unlatch --(R)--.
/// </summary>
public sealed class LadderCoilNode : LadderNode
{
    public CoilType CoilType { get; set; } = CoilType.Normal;
    public string TagName { get; set; } = string.Empty;

    [JsonIgnore]
    public bool IsEnergized { get; set; }
}

/// <summary>
/// Named input or output pin on a function block (e.g., PT, PV, R, IN1, IN2, OUT).
/// </summary>
public sealed class LadderPin
{
    public string Name { get; set; } = string.Empty;
    public string? TagName { get; set; }
    public double? LiteralValue { get; set; }
}

/// <summary>
/// IEC 61131-3 Function Block (Timers TON/TOF/TP, Counters CTU/CTD, Comparator CMP, Math ADD/SUB/MUL/DIV/MOV).
/// </summary>
public sealed class LadderFunctionBlockNode : LadderNode
{
    public FunctionBlockType BlockType { get; set; } = FunctionBlockType.TON;
    public string InstanceName { get; set; } = string.Empty;
    public string Operator { get; set; } = ">=";
    public List<LadderPin> Pins { get; set; } = [];

    [JsonIgnore]
    public double ElapsedSeconds { get; set; }

    [JsonIgnore]
    public int CurrentCount { get; set; }

    [JsonIgnore]
    public double EvaluatedNumericResult { get; set; }

    public LadderPin? GetPin(string name) =>
        Pins.FirstOrDefault(p => string.Equals(p.Name, name, StringComparison.OrdinalIgnoreCase));
}

/// <summary>
/// A single horizontal series path inside a parallel OR junction.
/// </summary>
public sealed class LadderBranch
{
    public List<LadderNode> Nodes { get; set; } = [];

    [JsonIgnore]
    public bool HasPowerOut { get; set; }
}

/// <summary>
/// Parallel OR branch junction: outputs power if any branch conducts power.
/// </summary>
public sealed class LadderParallelBranchNode : LadderNode
{
    public List<LadderBranch> Branches { get; set; } = [];
}

/// <summary>
/// A single Ladder Network (rung) evaluated left-to-right from the 24V power rail.
/// </summary>
public sealed class LadderRung
{
    public int NetworkNumber { get; set; } = 1;
    public string Title { get; set; } = "Network";
    public List<LadderNode> Nodes { get; set; } = [];
}

/// <summary>
/// Root AST of an IEC 61131-3 Ladder Logic program.
/// </summary>
public sealed class LadderProgram
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public string Title { get; set; } = "Ladder Program";
    public string Version { get; set; } = "1.0";
    public Dictionary<string, object> InitialMemory { get; set; } = new(StringComparer.OrdinalIgnoreCase);
    public List<LadderRung> Rungs { get; set; } = [];

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNameCaseInsensitive = true,
        Converters = { new JsonStringEnumConverter() }
    };

    public string ToJson() => JsonSerializer.Serialize(this, JsonOptions);

    public static LadderProgram? FromJson(string? json)
    {
        if (string.IsNullOrWhiteSpace(json)) return null;
        var program = JsonSerializer.Deserialize<LadderProgram>(json, JsonOptions);
        if (program is not null)
        {
            program.InitialMemory = new Dictionary<string, object>(
                program.InitialMemory,
                StringComparer.OrdinalIgnoreCase);
        }
        return program;
    }
}
