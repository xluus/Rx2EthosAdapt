# Rx2EthosAdapt (v1.0.0.2)

Read-only Eclipse Scripting API (ESAPI) binary plug-in for Varian Eclipse/ARIA (`v18.0`/`v18.1`) that exports ARIA **Draft** prescriptions into import-ready **Ethos Adaptive Template XML** files (`<TreatmentInstruction>`, SchemaVersion `2.0`). Designed with an **import-safe-first** architecture—validating OAR uniqueness, goal bounds, Ethos 4-case structure arithmetic, and target/structure references before generating XML.

## Documentation
- **Clinical Users (Dosimetrists):** [Dosimetrist User Guide](dosimetrist_user_guide.md) — plain-English step-by-step workflow
- **Structure Codes Reference:** [Verified Ethos Structure Catalog](ethos_structure_catalog.md) — full `Meaning / Code / Schema / SchemaVersion` table (93 OARs + 5 Control Regions + 4 Targets)
- **AI Coding Agents:** [AGENTS.md](AGENTS.md) — complete v1.0.0.2 engineering specification, ESAPI/Ethos invariants, and regeneration/test instructions

## Disclaimer
**This Eclipse Scripting API (ESAPI) script is NOT a medical device and is NOT cleared or approved by the FDA or any other regulatory authority for clinical use.** It is provided **"AS IS"**, without warranty of any kind, express or implied, and is not affiliated with or endorsed by Varian Medical Systems.

Any user or institution running this script assumes **sole and full responsibility** for commissioning, testing, validating, and independently verifying all outputs (including exported XML templates, structure names/codes, derivation formulas, doses, fractions, constraints, and priorities) prior to any clinical use, and takes **sole and full responsibility for all clinical results**. In no event shall the author or copyright holder be liable for any clinical error, treatment planning error, patient harm, or damages arising from the use or misuse of this software. See [LICENSE](LICENSE) for full MIT license terms.

---

## Key Features

- **Read-Only & Import-Safe:** Marked `[assembly: ESAPIScript(IsWriteable = false)]`; never modifies Eclipse or ARIA data.
- **Draft Rx Discovery & Single-Rx Picker:** Scans all courses/phases for `Draft` prescriptions (any technique). Proceeds automatically if 1 Draft Rx exists, or opens a single-selection WPF picker if multiple exist (1 XML per Rx).
- **Unified Single-Window WPF Workflow:**
  - **Top Collapsible Rx Pre-Check Banner:** Automatically surfaces missing target doses/fractions, duplicate single-instance OARs, unparseable/out-of-bounds goals, and missing contours inside an expandable banner (hidden when clean; missing Rx Fractions hard-blocks upfront).
  - **Resizable Layout, Side-by-Side Help & Patient-Safe Last Input:** Draggable horizontal `GridSplitter` between the read-only Rx reference panel and editor, non-modal **`Help / Examples`** reference window, and a **`Load Last Input`** button that appears only when a locally saved draft (`%LocalAppData%\Rx2EthosAdaptive\last_input.txt`) matches the SHA-256 hash of `Patient.Id|Rx.Id` (no PHI written to disk).
  - **Live Cursor-Aware Autocomplete & Snippet Tab-Stops:** Context-sensitive WPF `Popup`/`ListBox` autocomplete for `[Anatomy]` presets, `[Formula]` structures + interactive snippets (`Ring`, `AxisSymMargin`, `AsymMargin`, bare-LHS `PTV[i] = GTV[i]/CTV[i]/ITV[i] + 0 mm`) with `Tab`/`Shift+Tab` placeholder navigation, and `[P1]`–`[P4]`/`[RP]` shared Rx+StructureSet pools with patient-filtered paired-organ and target group shortcuts.
  - **Full Formula & Priority Dry-Run:** Clicking **`Generate Ethos XML`** runs a full in-memory dry-run of `[Anatomy]`, `[P1]`–`[P4]` Rx existence, `[RP]` valid structure existence (active StructureSet, Rx, or surviving `[Formula]` LHS; any constraint-less `[RP]` OAR/ControlRegion automatically receives a default Report-Only `MaximumDose` objective), all RHS target and non-target structure references, subtraction hyphen spacing, margin precision (`mm` integers only; `cm` max 1 decimal place), and Ethos 4-case arithmetic. Only `[Anatomy]` hard-blocks (disabling **`Generate Ethos XML`**); skippable warnings swap **`Generate Ethos XML`** in-place with **`Skip Invalid & Generate`** until edited.
  - **Copyable Export Summary:** Displays the saved file path and all warnings/skipped items in a scrollable window with **`Copy Input`** and **`Copy Summary`** buttons.
- **Verified Ethos Catalog ([93 OARs + 5 Control Regions](ethos_structure_catalog.md)):** Enforces single-instance OAR uniqueness, automatic `Rt`/`Lt` laterality aliases, and protects all 7 Ethos built-in composite OARs (`Both_kidneys`, `Both_lungs`, `Both_parotids`, `Both_breasts`, `Both_femurs`, `Hippocampi`, `Cochleas`) from invalid `<ContouringProtocol>` overrides.
- **Ethos 4-Case Formula Engine:** Supports symmetric/anisotropic/axis-symmetric margins, rings/walls, unions/subtractions, iterative target macros (`PTV[i] = GTV[i] + 3mm`), auto-formulas (`Liver-GTVs`, `Lungs-GTVs`, `CHBT = Portal_Vein + 1.5 cm`, `ContourRing`), and automatic decomposition of compound intersections into `tmp`/`tmp1` helper regions.
- **Read-Only MVS Volume Conversion:** Converts MVS constraints to Ethos `DoseVolume` goals using `Structure.Volume`, including 3D voxel-overlap volume calculation for `Liver-GTVs` and `Lungs-GTVs`.

---

## System Requirements

- **Eclipse / ESAPI:** v18.0
- **ARIA:** v18.1
- **.NET Framework:** v4.8 (x64)
- **IDE:** Visual Studio 2019 / 2022

---

## Modular Architecture

All four `.cs` files share `public partial class Script` under `namespace VMS.TPS` and compile into **one single `.esapi.dll`**:

```text
Rx2EthosAdapt/
├── README.md                              # Developer overview, build, test & deployment guide (this file)
├── dosimetrist_user_guide.md              # Clinical user guide for dosimetrists
├── ethos_structure_catalog.md             # Full Meaning / Code / Schema / SchemaVersion reference table
├── AGENTS.md                              # AI coding agent specification & regeneration guide
├── Rx2EthosAdapt.csproj                   # Single-DLL ESAPI plugin project (.NET 4.8 x64)
├── Rx2EthosAdaptive.cs                    # Entry point, Rx picker, unified WPF UI, autocomplete/snippets, Dry-Run, XML builder, Priorities
├── Rx2EthosAdaptive.Catalog.cs            # 93 OARs + 5 ControlRegions catalog, 7 paired organs, Rt/Lt aliases, colors, helpers
├── Rx2EthosAdaptive.Constraints.cs        # Target/OAR/FreeText/MVS parsers & read-only overlap volume math
├── Rx2EthosAdaptive.Formula.cs            # Formula parser, margin precision, CHBT/organ auto-formulas & Ethos 4-case validator
└── tests/
    └── Rx2EthosAdapt.Tests/               # Zero-NuGet offline unit test runner (.NET 4.8 x64)
        ├── Rx2EthosAdapt.Tests.csproj
        └── Program.cs
```

---

## Unit Tests

Run the offline unit test suite (21 tests covering catalog normalization, notes parsing, formula/margin rules, dry-run validation of `[Formula]`/`[P1]`–`[P4]`/`[RP]`, default `[RP]` `Dmax`, autocomplete & snippet tab-stops, constraint parsing, and Patient+Rx SHA-256 `Load Last Input` persistence):

```powershell
& "C:\Program Files\Microsoft Visual Studio\2022\Community\MSBuild\Current\Bin\MSBuild.exe" "tests\Rx2EthosAdapt.Tests\Rx2EthosAdapt.Tests.csproj" /p:Configuration=Release /p:Platform=x64 /nr:false /p:UseSharedCompilation=false /nologo /v:minimal
& "tests\Rx2EthosAdapt.Tests\bin\x64\Release\Rx2EthosAdapt.Tests.exe"
```

---

## Build & Deployment

1. **Open Project:** Open `Rx2EthosAdapt.csproj` (C# **Class Library (.NET Framework 4.8)** targeting **x64**) in Visual Studio.
2. **Verify Source Files:** Confirm all 4 `.cs` files (`Rx2EthosAdaptive*.cs`) are included in **Solution Explorer**.
3. **Verify References:**
   - `VMS.TPS.Common.Model.API` (from Eclipse ESAPI installation)
   - `VMS.TPS.Common.Model.Types` (from Eclipse ESAPI installation)
   - `PresentationCore`
   - `PresentationFramework`
   - `WindowsBase`
   - `System.Xml` & `System.Xml.Linq`
4. **Build:** Run **Build → Rebuild Solution** (`Release | x64`).
5. **Deploy to Eclipse:**
   - Copy **only** the compiled `Rx2EthosAdapt.esapi.dll` from the configured output directory (do **not** copy from `obj\`, and do **not** copy `VMS.TPS.Common.Model.*.dll` to the server).
   - Register and approve the read-only script in Eclipse Script Administration.

---

## Author & License

- **Version:** `v1.0.0.2`
- **Author:** Xueyan Lu
- **Copyright:** Copyright © 2026 Xueyan Lu (MIT License — see [LICENSE](LICENSE))
