# Rx2EthosAdaptive (v1.0.0.1)

> **Looking for the clinical instructions?** See the **[Dosimetrist User Guide (`docs/USER_GUIDE.md`)](docs/USER_GUIDE.md)** for a plain-English, step-by-step walkthrough with zero coding jargon.

**Rx2EthosAdaptive** is a read-only Eclipse Scripting API (ESAPI) binary plug-in that exports ARIA **Draft** prescriptions into **Ethos Adaptive Template XML** files (`<TreatmentInstruction>`, SchemaVersion `2.0`). It is designed with an **import-safe-first** architecture—validating OAR uniqueness, goal bounds, Ethos 4-case structure arithmetic, and target references before generating XML.

---

## Key Features

- **Read-Only & Import-Safe:** Marked `[assembly: ESAPIScript(IsWriteable = false)]`; never modifies Eclipse or ARIA data.
- **Draft Rx Discovery & Single-Rx Picker:** Scans all courses/phases for `Draft` prescriptions (any technique). Proceeds automatically if 1 Draft Rx exists, or opens a single-selection WPF picker if multiple exist (1 XML per Rx).
- **Unified Single-Window WPF Workflow:**
  - **Top Collapsible Rx Pre-Check Banner:** Automatically surfaces missing target doses/fractions, duplicate single-instance OARs, unparseable/out-of-bounds goals, and missing contours inside an expandable banner (hidden when clean; missing Rx Fractions hard-blocks upfront).
  - **Resizable Layout & Side-by-Side Help:** Includes a draggable horizontal `GridSplitter` between the read-only Rx reference panel and the editor, plus a non-modal **`Help / Examples`** reference window.
  - **Full Formula Dry-Run & Escape Hatch:** **`Check Input`** and **`Generate Ethos XML`** run a full in-memory dry-run of `[Anatomy]`, `[P1]`–`[P4]` Rx existence, RHS targets (`GTV*`/`PTV*`/`ITV*`/`CTV*`), subtraction hyphen spacing, margin precision (`mm` integers only; `cm` max 1 decimal place), and Ethos 4-case arithmetic. Only `[Anatomy]` hard-blocks; all other flagged issues can be fixed inline or bypassed via **`Skip Invalid & Export`** without corrupting the XML.
  - **Copyable Export Summary:** Displays the saved file path and all warnings/skipped items in a scrollable window with a **`Copy Summary`** button.
- **Verified Ethos Catalog (89 OARs + 5 ControlRegions):** Enforces single-instance OAR uniqueness and protects all 7 Ethos built-in composite OARs (`Both_kidneys`, `Both_lungs`, `Both_parotids`, `Both_breasts`, `Both_femurs`, `Hippocampi`, `Cochleas`) from invalid `<ContouringProtocol>` overrides.
- **Ethos 4-Case Formula Engine:** Supports symmetric/anisotropic/axis-symmetric margins, rings/walls, unions/subtractions, iterative target macros (`PTV[i] = GTV[i] + 3mm`), auto-formulas (`Liver-GTVs`, `Lungs-GTVs`, `ContourRing`), and automatic decomposition of compound intersections into `tmp`/`tmp1` helper regions.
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
Rx2EthosAdaptive/
├── README.md                          # Developer & deployment documentation (this file)
├── Rx2EthosAdaptive.cs                # Entry point, Rx picker, unified WPF UI, Dry-Run, XML builder, Priorities
├── Rx2EthosAdaptive.Catalog.cs        # 89 OARs + 5 ControlRegions catalog, 7 paired organs, colors, helpers
├── Rx2EthosAdaptive.Constraints.cs    # Target/OAR/FreeText/MVS parsers & read-only overlap volume math
├── Rx2EthosAdaptive.Formula.cs        # Formula parser, margin precision & Ethos 4-case validator
└── docs/
    ├── USER_GUIDE.md                  # Dosimetrist clinical user guide
    └── CODING_PROMPT.md               # Master specification / prompt for future maintenance
```

---

## Build & Deployment

1. **Create / Open Project:** Create a C# **Class Library (.NET Framework 4.8)** project targeting **x64** in Visual Studio (e.g., `Rx2EthosAdaptive.csproj`).
2. **Add Source Files:** Place all 4 `.cs` files in the project directory and ensure all 4 are included in **Solution Explorer**.
3. **Verify References:**
   - `VMS.TPS.Common.Model.API` (from Eclipse ESAPI installation)
   - `VMS.TPS.Common.Model.Types` (from Eclipse ESAPI installation)
   - `PresentationCore`
   - `PresentationFramework`
   - `WindowsBase`
   - `System.Xml` & `System.Xml.Linq`
4. **Build:** Run **Build → Rebuild Solution** (`Release | x64`).
5. **Deploy to Eclipse:**
   - Copy **only** the compiled `Rx2EthosAdaptive.esapi.dll` from `bin\x64\Release\` (do **not** copy from `obj\`, and do **not** copy `VMS.TPS.Common.Model.*.dll` to the server).
   - Register and approve the read-only script in Eclipse Script Administration.

---

## Clinical Disclaimer & Author

- **Version:** `v1.0.0.1` (Initial Release)
- **Author:** Xueyan Lu — University of Miami / Sylvester Comprehensive Cancer Center (SCCC)
- **Copyright:** © 2026 UM SCCC. All rights reserved.
- **Disclaimer:** This script is intended to assist clinical workflow by generating draft Ethos template XML files. All imported structures, derivations, priorities, and clinical goals **must** be independently reviewed and verified in Ethos by a qualified medical physicist / dosimetrist / physician prior to clinical use.