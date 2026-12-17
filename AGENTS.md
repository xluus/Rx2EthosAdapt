# AGENTS.md — Rx2EthosAdapt Specification & Engineering Guide (v1.0.0.2)

This file is the authoritative specification and instruction manual for AI coding agents maintaining, extending, or regenerating **Rx2EthosAdapt** (an ESAPI binary plug-in for Eclipse/ESAPI `v18.0` and ARIA `v18.1` that exports ARIA **Draft** Prescriptions to Ethos Adaptive Template XML files, `<TreatmentInstruction>` SchemaVersion `2.0`).

Use **[ethos_structure_catalog.md](ethos_structure_catalog.md)** as the single source of truth for all verified Ethos `Meaning` / `Code` / `Schema` / `SchemaVersion` values and aliases.

---

## 0. Build, Test & Verification Commands

Target framework: **.NET Framework 4.8 (`x64`)**, **C# 7.3 compatible syntax**, **zero NuGet dependencies** (must compile offline on clinical workstations into a single `.esapi.dll`).

After **every** code change, verify both the single-DLL ESAPI plugin build and all offline unit tests:

```powershell
# 1. Verify ESAPI plugin compilation (into isolated obj folder to avoid modifying ..\..\plugins)
& "C:\Program Files\Microsoft Visual Studio\2022\Community\MSBuild\Current\Bin\MSBuild.exe" "Rx2EthosAdapt.csproj" /p:Configuration=Release /p:Platform=x64 /p:OutputPath=obj\verify_build\ /nr:false /p:UseSharedCompilation=false /nologo /v:minimal
Remove-Item -Recurse -Force "obj\verify_build" -ErrorAction SilentlyContinue

# 2. Build and run all unit tests (must exit 0 with 0 failures)
& "C:\Program Files\Microsoft Visual Studio\2022\Community\MSBuild\Current\Bin\MSBuild.exe" "tests\Rx2EthosAdapt.Tests\Rx2EthosAdapt.Tests.csproj" /p:Configuration=Release /p:Platform=x64 /nr:false /p:UseSharedCompilation=false /nologo /v:minimal
& "tests\Rx2EthosAdapt.Tests\bin\x64\Release\Rx2EthosAdapt.Tests.exe"
```

---

## 1. Critical Engineering & Safety Principles

1. **Strict ESAPI API Compliance:**
   - Read-only script: `[assembly: ESAPIScript(IsWriteable = false)]`. Never mutate Eclipse or ARIA data.
   - Prescriptions are **not** directly on `Patient`; traverse `Patient.Courses` → `Course.TreatmentPhases` → `phase.Prescriptions`.
   - Use `RTPrescriptionConstraint.ConstraintType` (NOT `Type`).
   - Always format and parse numbers with `CultureInfo.InvariantCulture` (decimal dot `.`).
   - Clean hidden/full-width characters and whitespace before numeric parsing.
2. **Import-Safe First (Zero Guessing):**
   - Generating a 100% Ethos-importable XML is strictly more important than completeness. Never invent unknown Ethos XML tags, FMA codes, or unsupported `<StructureArithmetic>` trees; skip invalid items and report clear warnings.
   - Verified Ethos XML examples (`example1.xml`–`example4.xml`) take precedence over any text list if any conflict arises.
3. **Modular Single-DLL Architecture (`namespace VMS.TPS`, `public partial class Script`):**
   - `Rx2EthosAdaptive.cs` — Assembly metadata & disclaimer, `Execute()` entry point, Draft Rx discovery, single-Rx picker, Rx Pre-Check, `RxValidationContext`, live autocomplete & snippet tab-stop engine, unified WPF UI, Patient+Rx SHA-256 `Load Last Input`, `RunFullInputDryRun`, XML builder, `DisplayName`, `ContourRing`, Priorities, default `[RP]` `Dmax`, Export Summary (`Copy Input` + `Copy Summary`).
   - `Rx2EthosAdaptive.Catalog.cs` — Verified Ethos catalog (93 OARs + 5 Control Regions + 4 Targets), automatic `Rt`/`Lt` laterality aliases, single-instance uniqueness guard, 7 built-in composite OAR protections, 7 paired-organ 3-organ / `*_each` expansion rules, `CHBT` alias normalization, fixed + dynamic color pool, and utility helpers (`FormatIntMm`, `Format2Decimals`).
   - `Rx2EthosAdaptive.Constraints.cs` — Target/OAR/FreeText/MVS constraint parsers, automatic target coverage upgrade (`V100%`/`V95% >= 95%`), goal bounds validation (`> 0`, `<= 200 Gy`, rel vol `<= 100%`), XML `<Objective>` builders, and read-only `StructureSet` / `Liver-GTVs` / `Lungs-GTVs` voxel-overlap volume calculation.
   - `Rx2EthosAdaptive.Formula.cs` — Recursive-descent formula parser, strict integer-mm / max 1-decimal-cm margin precision validator, subtraction hyphen spacing validator, Ethos 4-case arithmetic validator, compound Intersection decomposition (`tmp`, `tmp1`, ...), iterative target macro expansion (`PTV[i]`/`GTV[i]`/`CTV[i]`/`ITV[i]`/`IGTV[i]`), auto-formulas (`Liver-GTVs`, `Lungs-GTVs`, `CHBT = Portal_Vein + 1.5 cm`), and RHS reference extraction.
   - `tests/Rx2EthosAdapt.Tests/` — Offline `.NET 4.8` console unit test project compiling the 4 `.cs` files via `<Link>` so tests directly exercise `private` methods on `partial class Script` without altering the production DLL.
4. **Metadata, Privacy & Disclaimer:**
   - Author & Copyright: **`Xueyan Lu`** only; **`[assembly: AssemblyCompany("")]`** must remain empty; never include institutional/hospital affiliations.
   - Maintain clear **DISCLAIMER** headers stating the script is not a medical device, is provided "AS IS" without warranty, and users assume sole and full responsibility for testing, validation, independent verification, and all clinical results.
   - Never write PHI (MRN, patient name, Rx ID in plaintext) to `%LocalAppData%` or temp files; `Load Last Input` must key strictly by one-way **SHA-256** of `Patient.Id|Rx.Id`.

---

## 2. Prescription Discovery, Pre-Check & Target Rules

- **Draft Rx only:** Process only prescriptions where `Status == "Draft"` (ignore Approved and all other statuses; do not filter by `Technique`).
- **Single-Rx Picker:**
  - 0 Draft Rx → info `MessageBox` and exit.
  - 1 Draft Rx → open main configuration window directly.
  - >1 Draft Rx → WPF single-selection picker (`ListBox`, `SelectionMode.Single`) listing Course, Rx Name, Site, Technique, Fractions, and Targets; export 1 XML per selected Rx.
- **Fatal Fractions Check:** If `rxFractions <= 0`, show error `MessageBox` and exit immediately (`<PrescribedSessions>` is required).
- **Top Collapsible Rx Pre-Check Banner (inside main window, hidden when 0 issues):**
  1. Target/PTV missing prescribed Dose or Fractions (inspecting both `rx.Targets` and `rx.TargetConstraintsWithoutTargetLevel`).
  2. Duplicate single-instance OARs/ControlRegions in Rx (note: listing `Kidneys` combined + `Kidney_each` together is valid; listing `Kidney_each` + `Kidney_L` is a duplicate). On export, skip duplicate OAR entries completely and log an `[Error]`.
  3. Unparseable / missing-unit / invalid-character constraints.
  4. Out-of-bounds goals (`Dose <= 0`, `Volume <= 0`, Relative Volume `> 100%`, Absolute Dose `> 200 Gy`).
  5. Relative `%` OAR `D` constraint when Rx has multiple distinct dose levels.
  6. Unconvertible MVS constraint (missing/empty OAR volume or `remainingVol <= 0`).
  7. Rx structures missing or empty in `context.StructureSet`, excluding formula-derivable structures (`PRV`, `Ring`, `-`, `+`, `Eff`, `Uninvolved`, `opt*`, `tmp`, `CHBT` when `Portal_Vein` exists, `PTV*` when base GTV/CTV/ITV exist, `LiverEff`/`Liver-GTVs` when `Liver` exists, `LungsEff`/`Lungs-GTVs` when `Both_lungs` or `Lung_L` & `Lung_R` exist, and any of the 7 composite paired organs when both L & R exist).
  - Do not display benign notices (`No constraint`, `Generic healthy tissue` fallback) in the Pre-Check banner.
- **Target Rules:**
  - Any target/PTV with constraints missing valid Dose/Fractions is skipped (and dependent formulas cascade-skipped).
  - Deduplicate identical constraint rows per structure.
  - In ARIA 18.1 `MinimumDvhDose` / `MaximumDvhDose`, `Value1` = Volume and `Value2` = Dose.
  - **Automatic Target Coverage Upgrade:** If Rx lists `V100% >= 95%` or `V95% >= 95%`, export:
    - `<ClinicalGoal>`: `VolumeDose`, `ShouldBeMore`, Volume `98 Relative`, Dose `100` (or `95`) `Relative`
    - `<AcceptableVariation>`: `VolumeDose`, `ShouldBeMoreOrEqual`, Volume `95 Relative`, Dose `100` (or `95`) `Relative`
  - All other target constraints export verbatim.

---

## 3. Structure Naming, 7 Paired Organs, Auto-Formulas & Constraints

- **Sanitization & Normalization:** Case-insensitive matching; trim whitespace and replace internal spaces with `_`; normalize leading-dot decimals (`D.01 cc < .5 Gy` → `D0.01cc < 0.5Gy`, `.3cm` → `0.3cm`).
- **7 Paired Organs** (Kidney, Lung, Parotid, Breast, Femur head & neck, Hippocampus, Cochlea — see exact codes in [ethos_structure_catalog.md](ethos_structure_catalog.md)):
  - **Combined** (`Kidneys`, `*combine*`, `Both_*`, etc.): create **3 organs** (Left, Right, Composite), attach Rx constraints to Composite ONLY, and NEVER emit `<ContouringProtocol>` on the built-in composite.
  - **Each** (`*_each`, `*each*`, e.g., `Kidney*(each`): expand to **2 organs** (`Kidney_L`, `Kidney_R` only; no Composite) and apply Rx constraints to both.
- **Catalog & Auto-Formula Aliases:**
  - `SpineCanal` / `Spine_Canal` → `Spinal canal` (`FMA|9680`); `Cord` → `Spinal cord` (`FMA|7647`), preserving sanitized Rx `<Name>`.
  - `LiverEff` / `Liver-GTVs`: if no user formula is supplied, auto-generate `Liver - GTVs - CTVs - ITVs`.
  - `LungsEff` / `LungEff` / `Lungs-GTVs` / `Lung-GTVs`: if no user formula is supplied, register `Lung_L` & `Lung_R` and auto-generate `Union(Lung_L, Lung_R) - GTVs - CTVs - ITVs`.
  - `CHBT` / `CentralHepatobiliaryTract` / `CentralHepatobiliaryTract(CHBT)`: standardize `<Name>` to `CHBT`; if no user formula is supplied, register `Portal_Vein` (`FMA|66645`) and auto-generate `CHBT = Portal_Vein + 1.5 cm` (`MarginValue = 15`).
  - Automatic `Rt` / `Lt` laterality aliases for every Left/Right OAR in `VerifiedOarCatalog`.
  - Pre-collect `[Formula]` LHS keys before registering Rx OARs so formula-defined Rx structures (e.g. `Cord+5mm`) immediately register as `Generic healthy tissue` in `<ControlRegions>` without OAR catalog warnings.
- **Dose Units & Truncation:** Convert all absolute doses (`Gy`/`cGy`) to **Gy**; truncate (do not round) constraint dose & volume values to at most **2 decimal places**.
- **OAR Constraints (`Rx2EthosAdaptive.Constraints.cs`):**
  - Standard `MaximumDose` / `MaximumMeanDose` + FreeText `D`/`V`/`MVS`/`Max`/`Mean` (`${Type}${num}${unit} < ${num}${unit}`, optional right-side range `yy-zz` for `<AcceptableVariation>`).
  - `%` dose on OAR `D` constraints allowed only for single-dose-level Rx (converted to absolute Gy); skipped & warned for multi-dose-level Rx.
  - **MVS Conversion:** Strip `>` only for MVS; resolve OAR volume from `StructureSet` (with sum fallback for `Both_kidneys`/`Both_lungs` and read-only 3D `GetSegmentProfile` overlap fallback for `Liver-GTVs`/`Lungs-GTVs`); export `D{remainingVol}cc < {dose}Gy`.
  - Fixed Ethos phase defaults (not UI checkboxes): `Adaptive="true"`, `Stereotactic="true"`, `Normalization="NoNormalization"`, `MotionManagement IsEnabled="false"`, `AutoGenerateContourRing=true`.

---

## 4. Unified WPF Configuration Window, Live Autocomplete & Dry-Run Validation

### Window Layout (`ShowInputDialog`)
- **Row 0:** Collapsible amber Rx Pre-Check `Expander` (hidden when 0 issues).
- **Row 1:** Read-only `Draft Prescription Reference` panel (`Height = 165`, resizable).
- **Row 2:** Horizontal `GridSplitter` (`Height = 6`).
- **Row 3:** Multi-line `TextBox` (`notesEditor`, Consolas 12pt) with `[Anatomy]`, `[Formula]`, `[P1]`–`[P4]`, `[RP]` default template (comments `<!-- ... -->` ignored).
- **Row 4:** Collapsible inline Validation Feedback `Expander` (hidden by default; expands red on fatal `[Anatomy]` error, amber on skippable warnings).
- **Row 5 (Action Bar):**
  - **Left:** **`Help / Examples`** (non-modal side-by-side reference window) + **`Load Last Input`** (shown **only** when `%LocalAppData%\Rx2EthosAdaptive\last_input.txt` matches `ComputePatientRxHash(Patient.Id, Rx.Id)`).
  - **Right (always 2 buttons — no `Check Input` button):**
    - Normal / clean: **`Generate Ethos XML`** + **`Cancel`**
    - Skippable warnings: **`Skip Invalid & Generate`** *(amber, swaps in-place hiding `Generate Ethos XML`)* + **`Cancel`**
    - Fatal error (`[Anatomy]`): **`Generate Ethos XML`** *(disabled)* + **`Cancel`**
    - Any text edit in `notesEditor` automatically resets back to enabled **`Generate Ethos XML`**.

### Live Cursor-Aware Autocomplete & Snippet Tab-Stops
- Floating WPF `Popup` + `ListBox` (`MaxWidth = 600`) anchored at `notesEditor.GetRectFromCharacterIndex`, suppressed inside `<!-- ... -->` comments.
- Controls: `Up`/`Down` navigate, `Tab`/`Enter`/click accept (using `Select` + `SelectedText` to preserve `Ctrl+Z` undo), `Esc` close, `Ctrl+Space` show all.
- **Section pools:**
  - **`[Anatomy]`:** 30 alphabetical Ethos presets (`Region, Site, Laterality`).
  - **`[Formula]`:** Transferred `Rx + active StructureSet` base structures + prior `[Formula]` LHS + built-in formula tokens (`BODY`, `CTV[i]`, `GTV[i]`, `ITV[i]`, `PTV[i]`, `CTVs`, `GTVs`, `ITVs`, `PTVs`, `Targets`) + interactive snippets:
    - `Ring(${Structure}, ${inner_mm}, ${outer_mm})`
    - `AxisSymMargin(${Structure}, Lat=${0mm}, AP=${0mm}, SI=${0mm})`
    - `AsymMargin(${Structure}, L=${0mm}, R=${0mm}, A=${0mm}, P=${0mm}, S=${0mm}, I=${0mm})`
    - On bare LHS (first token on a `[Formula]` line with no `=` anywhere on the line), show ordered iterative templates instead of bare `PTV[i]`:
      1. `PTV[i] = GTV[i] + ${0} mm`
      2. `PTV[i] = CTV[i] + ${0} mm`
      3. `PTV[i] = ITV[i] + ${0} mm`
  - **`[P1]`–`[P4]` and `[RP]`:** Share the **exact same** `Rx + active StructureSet` base structures as `[Formula]`, plus all `[Formula]` LHS names, plus **patient-filtered** group shortcuts (`BuildApplicablePriorityGroupShortcuts`: only show paired-organ shortcuts like `Lung_each`/`Lungs` when that organ exists for this patient, and target macros `Targets`/`PTVs`/`GTVs`/`CTVs`/`ITVs` only when matching targets exist). Never include formula snippets.
- **Snippet Tab-Stop Session (`ActiveSnippetSession`):**
  - Accepting a snippet immediately selects placeholder #0 (`Structure` or `0`).
  - Typing a structure prefix or pressing `Ctrl+Space` inside a placeholder opens structure autocomplete and updates remaining field offsets cleanly without ending the session.
  - `Tab` / `Shift+Tab` jumps forward/backward through fields; final `Tab` or `Enter` exits cleanly to the end of the formula (preventing accidental mid-line splits); `Esc`, `Undo`/`Redo`, or moving outside snippet bounds ends snippet mode.

### Full In-Memory Dry-Run (`RunFullInputDryRun`)
1. **Fatal (hard-block):** ONLY `[Anatomy]` missing, duplicated, empty, or invalid format (`Region, Site, Laterality`).
2. **Skippable warnings (excluded cleanly from `FilteredNotes`):**
   - **`[P1]`–`[P4]`:** Must exist in Draft **Rx** (by transferred canonical key, single-instance OAR code, or matching Rx group keyword).
   - **`[Formula]`:** Subtraction hyphen spacing, margin precision (integer `mm`; max 1-decimal `cm`), unmatched iterative `PTV[i]`, **all RHS structure references** — targets (`GTV*`/`PTV*`/`ITV*`/`IGTV*`/`CTV*`) checked by exact match against active `StructureSet`, Rx, or earlier `[Formula]` LHS; non-target structures checked against active `StructureSet` (exact ID, normalized OAR alias, or single-instance catalog code), Draft Rx, earlier `[Formula]` LHS, `BODY`, and auto-derived `CHBT`/`Liver-GTVs`/`Lungs-GTVs` when their source exists — plus full parse through `FormulaParser`, `TryNormalizeIntersectionForEthos`, `ValidateEthosArithmeticTree`, and `IsBuiltInEthosDerivedOar`.
   - **`[RP]` (validated after `[Formula]` dry-run):** Every `[RP]` item must be a **valid structure** found in **active `StructureSet`, Draft `Rx`, or surviving `[Formula]` LHS** (plus `ContourRing` and matching group shortcuts). Valid items pass silently and export; unrecognized items (or failed formula LHS) are flagged and skipped.

---

## 5. Formula Engine, Ethos 4-Case Rules & XML Export

- **Ethos 4-Case `<ContouringProtocol>` Validator (`ValidateEthosArithmeticTree`):**
  1. **Case Margin:** `<Margin>` or `<AnisotropicMargin>` wrapping a single `<Structure>` (optionally intersected with `Body` at root).
  2. **Case Wall:** `<Wall>` (`<InnerWallValue>`, `<OuterWallValue>`, `inner < outer`) wrapping a single `<Structure>` (optionally intersected with `Body` at root).
  3. **Case Intersection:** `<Intersection>` of two single `<Structure>` operands (compound operands auto-decomposed into cached helper Control Regions `tmp`, `tmp1`, ...).
  4. **Case Combination:** Left-associative `<Union>`/`<Subtraction>` chain whose leaves are single `<Structure>` or symmetric `<Margin>(<Structure>)`, optionally intersected with `Body` at root only.
- **BODY Policy:** Regular formulas do **not** auto-crop to `BODY`; only `ContourRing` auto-intersects with `BODY`.
- **Anisotropic DICOM HFS Axis Mapping:** `-X=R, +X=L, -Y=A, +Y=P, -Z=I, +Z=S`. Both `AsymMargin` and `AxisSymMargin` require strictly positive (`> 0`) whole-mm values.
- **ContourRing:** Axis-symmetric (`30 mm` Lat, `30 mm` AP, `20 mm` SI) around all valid PTVs (via `AllPTVs_Union` if >1 PTV) `& Body`, with default Report-Only `MaximumDose` objective.
- **Priorities & Default `[RP]` `Dmax`:**
  - `<Priority>` 1–4 with sequential `<PriorityWithinGroup>` starting at 1 per group; unlisted Targets default to Priority `2`; unlisted OARs/ControlRegions default to Priority `4`; `[RP]` omits priority tags.
  - `RegisterPriorityOnlyStructures` exports valid `[RP]` structures not already in Rx/Formula (including `*_each` expansions).
  - `AddDefaultReportOnlyMaxDoseObjectives` adds a default Report-Value-Only `MaximumDose` objective (`<Type>MaximumDose</Type>`, `<Volume><Value>0</Value><Unit>Absolute</Unit></Volume>`, no `<Qualifier>`/`<Dose>`/`<Priority>`) for any non-target `[RP]` OAR/ControlRegion that has no objectives yet in `<PhaseOARObjectives>`.
- **`<DisplayName>` & Default Filename:** `z_{MRN}_{Last3}_{Site}{Lat}_{HighestPTVGy}Gy` (`Lat` = `L`/`R`/`B` or omitted if `None`). Omit `<Laterality>` when `None`; omit `<Notes>`; omit `<PhaseOARObjectives>` if empty.
- **Colors:** Fixed clinic ARGB colors for GTV/ITV, CTV, PTV (Magenta `4294902015`), Liver, Stomach, Spinal cord/canal, Bowel/Large/Small bowel, Duodenum, ContourRing; non-colliding random pool for remaining structures.
- **Export Summary (`ShowExportSummaryDialog`):** Suppress all `[Info]` messages; show saved file path + numbered warnings/skipped items with **`Copy Input`**, **`Copy Summary`**, and **`OK`** buttons.

---

## 6. Keeping Docs & Tests in Sync

When adding or changing any feature:
1. Update the relevant unit tests in `tests/Rx2EthosAdapt.Tests/Program.cs` and confirm 100% pass.
2. Update `dosimetrist_user_guide.md` (clinical behavior), `README.md` (developer summary), `ethos_structure_catalog.md` (if any structure code/alias changes), and this `AGENTS.md` (if any specification/invariant changes).

