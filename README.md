# Avalonia.LadderLogic

[![Build & Test](https://github.com/ihsanyamak/Avalonia.LadderLogic/actions/workflows/ci.yml/badge.svg)](https://github.com/ihsanyamak/Avalonia.LadderLogic/actions/workflows/ci.yml)
[![License: MIT](https://img.shields.io/badge/License-MIT-blue.svg)](LICENSE)
[![.NET 8](https://img.shields.io/badge/.NET-8.0-512BD4.svg)](https://dotnet.microsoft.com/)
[![Avalonia 11](https://img.shields.io/badge/Avalonia-11-8B44AC.svg)](https://avaloniaui.net/)

An **IEC 61131-3** **PLC Ladder Logic (LD)** AST, polymorphic JSON serializer, scan-cycle execution engine, and **Avalonia 11** live power-flow diagram viewer in C#.

---

## Features

- **Zero-Dependency Core Engine (`LadderLogic.Core`)**
  - Contacts: **NO** (`--| |--`), **NC** (`--|/|--`), **Rising Edge** (`--|P|--`), **Falling Edge** (`--|N|--`)
  - Parallel **OR** Branches (`LadderParallelBranchNode`) for seal-in latch circuits
  - IEC Timers: **`TON`** (On-Delay), **`TOF`** (Off-Delay), **`TP`** (Pulse) with injectable `TimeProvider` for deterministic testing
  - IEC Counters: **`CTU`** (Count-Up), **`CTD`** (Count-Down) with edge triggering & reset
  - Comparators & Math: **`CMP`** (`==`, `!=`, `>`, `<`, `>=`, `<=`), **`ADD`**, **`SUB`**, **`MUL`**, **`DIV`**, **`MOV`**
  - Coils: **Normal** `--( )--`, **Inverted** `--(/)--`, **Set/Latch** `--(S)--`, **Reset/Unlatch** `--(R)--`
  - Polymorphic `System.Text.Json` AST persistence (`ToJson()` / `FromJson()`)
- **Live Avalonia Diagram Control (`LadderLogic.Avalonia`)**
  - Native `DrawingContext` renderer with 24V power rails, real-time green energized power-flow tracing, timer `ET` and counter `CV` overlays.
- **Interactive Sandbox (`samples/LadderLogic.Sandbox`)**
  - Desktop sandbox (50 ms UI timer) featuring Motor Start/Stop seal-in latch, TON delay timer, and CTU batch counter inside a scrollable diagram view.

---

## Quick Example

```csharp
using LadderLogic.Core.Ast;
using LadderLogic.Core.Execution;

var program = new LadderProgram
{
    Title = "Motor Seal-In",
    Rungs =
    [
        new LadderRung
        {
            Nodes =
            [
                new LadderParallelBranchNode
                {
                    Branches =
                    [
                        new LadderBranch { Nodes = [new LadderContactNode { ContactType = ContactType.NO, TagName = "Start" }] },
                        new LadderBranch { Nodes = [new LadderContactNode { ContactType = ContactType.NO, TagName = "Motor" }] }
                    ]
                },
                new LadderContactNode { ContactType = ContactType.NC, TagName = "Stop" },
                new LadderCoilNode { CoilType = CoilType.Normal, TagName = "Motor" }
            ]
        }
    ]
};

var engine = new LadderExecutionEngine();
var ctx = new LadderExecutionContext();
ctx.SetValue("Start", true);
engine.ExecuteScanCycle(program, ctx);
// ctx.GetBool("Motor") == true (stays latched after Start returns to false)
```

---

## Build, Run Sandbox & Test

```bash
dotnet build --configuration Release
dotnet test --configuration Release
dotnet run --project samples/LadderLogic.Sandbox
```

## Scope Note

`LadderDiagramControl` is a lightweight live-monitoring diagram viewer (rendering power flow, timers, and counters dynamically) rather than a full drag-and-drop IDE editor. `CTU` uses the standard `R` (Reset) pin and `CTD` uses the standard IEC 61131-3 `LD` (Load) pin.

## License

MIT — see [LICENSE](LICENSE).

## Author

Developed by [İhsan Yamak](https://github.com/ihsanyamak).
