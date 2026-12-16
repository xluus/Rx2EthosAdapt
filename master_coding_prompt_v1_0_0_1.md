# Rx2EthosAdaptive — Master Coding Prompt (v1.0.0.1)

```
Write an ESAPI binary plug-in script (`Rx2EthosAdaptive`, v1.0.0.1) for Eclipse/ESAPI v18.0 and ARIA v18.1 that exports ARIA Draft Prescriptions to Ethos Adaptive Template XML files (`<TreatmentInstruction>`, SchemaVersion `2.0`).

=== CRITICAL ENGINEERING PRINCIPLES ===
1. Strict ESAPI API Compliance: Use ONLY classes, properties, and methods defined in the attached `VMS.TPS.Common.Model.API.xml` and `VMS.TPS.Common.Model.Types.xml`.
   - Read-only script: `[assembly: ESAPIScript(IsWriteable = false)]`.
   - Prescriptions are NOT on `Patient`; traverse `Patient.Courses` -> `Course.TreatmentPhases` -> `phase.Prescriptions`.
   - Use `RTPrescriptionConstraint.ConstraintType` (NOT `Type`).
   - Always format/parse numbers with `CultureInfo.InvariantCulture` (decimal dot `.`).
   - Use Regex to clean hidden characters/spaces before parsing numeric values.
2. Zero Guessing / Import-Safe First: Never guess unknown Ethos XML tags, FMA codes, or unsupported arithmetic structures. Generating a valid, importable Ethos XML is strictly more important than completeness—if anything is uncertain or invalid, skip it and log a clear warning for manual adjustment. Always prefer the attached Ethos XML templates (`ART_Prostate_5Fx_3625cGy+BST.xml`, `LU TBD color test V2.xml`, `LU TBD HN Test.xml`, `LU test3(1).xml`) over any text list if any conflict exists.
3. Modular Multi-File Deliverable Format (Avoids Single-File Token Bottlenecks):
   - Split `public partial class Script` (in `namespace VMS.TPS`) cleanly into 4 `.cs` files that compile into ONE single `.esapi.dll` in Visual Studio:
     1. `Rx2EthosAdaptive.cs` — Assembly metadata, `Execute()` entry point, Draft Rx discovery, single-Rx WPF picker (when >1 Draft Rx exist), Rx Pre-check, unified WPF configuration window (top collapsible Pre-Check banner, resizable `GridSplitter`, inline Dry-Run validation panel, side-by-side `Help / Examples` window, copyable Export Summary), Notes parser, XML builder, `DisplayName`, `ContourRing`, Priorities.
     2. `Rx2EthosAdaptive.Catalog.cs` — Complete verified Ethos OAR/ControlRegion catalog (89 OARs + 5 ControlRegions), single-instance uniqueness guard, 7 built-in composite OAR protections, 7 paired-organ 3-organ/`*_each` rules, fixed & dynamic color pool, aliases & utility helpers (`FormatIntMm`, `Format2Decimals`).
     3. `Rx2EthosAdaptive.Constraints.cs` — Target/OAR/FreeText/MVS constraint parsers, target coverage upgrade (`V100%`/`V95% >= 95%`), goal bounds validation, XML `<Objective>` builders, and read-only `StructureSet` / `Liver-GTVs` / `Lungs-GTVs` voxel-overlap volume calculation.
     4. `Rx2EthosAdaptive.Formula.cs` — Recursive-descent formula parser, strict margin precision validator (`mm` integer only; `cm` max 1 decimal place), Ethos 4-case arithmetic validator, compound Intersection helper decomposition (`tmp`, `tmp1`, ...), iterative target macro expansion (`PTV[i]`/`GTV[i]`/`CTV[i]`/`ITV[i]`), `Liver-GTVs` & `Lungs-GTVs` auto-formulas, and RHS reference extraction.
   - Organize every file with Visual Studio `#region` / `#endregion` blocks for easy folding and provide them as downloadable `.cs` files (plus a combined `.zip`).
   - Ask me first if anything is unclear before writing code.

=== 1. PRESCRIPTION DISCOVERY, PICKER, PRE-CHECK & TARGET RULES ===
- Process ONLY prescriptions where `Status == "Draft"` (ignore Approved and all other statuses; do NOT filter by `Technique`).
- Multi-Rx Single-Selection Picker:
  - If 0 Draft Rx exist -> show info message and exit.
  - If 1 Draft Rx exists -> proceed directly without prompting.
  - If >1 Draft Rx exist -> show a WPF single-selection picker window (`ListBox`, `SelectionMode.Single`) listing Course, Rx Name, Site, Technique, Fractions, and Targets so the user selects **ONE** Rx to export into **ONE** XML file (never combine multiple Rx's into one XML).
- Fatal Fractions Check: If the selected Rx has no valid Number of Fractions (`rxFractions <= 0`), show an error `MessageBox` and exit immediately (Ethos XML requires `<PrescribedSessions>`).
- Top Collapsible Rx Pre-Check Banner (embedded inside the main WPF configuration window — NO separate Pre-Check modal popup):
  - Validate Rx constraints, single-instance OAR uniqueness, and active `context.StructureSet` upfront.
  - Display a collapsible amber `Expander` banner at the top of the main window ONLY when genuine issues exist (hidden / 0 px when clean):
    1. Target/PTV missing prescribed Dose or Fractions (including `TargetConstraintsWithoutTargetLevel`).
    2. Duplicate single-instance OARs/ControlRegions in Rx (same structure listed twice, or two names/aliases resolving to the same single-instance Ethos code, e.g., `Bowel` twice or `Kidney_each` + `Kidney_L`; note that listing `Kidneys` combined + `Kidney_each` together is valid and NOT a duplicate). Only `Generic healthy tissue` (`HealthyTissue`), `Pacemaker` (`A-11100`), `Unidentified structure` (`NormalTissue`), and `Markers` (`RID49905`) may appear more than once; all other OARs/ControlRegions (including `Bowel bag`) may appear at most ONCE.
    3. Unparseable / missing-unit / invalid-character constraints (e.g., `0.3 < 2200`).
    4. Out-of-bounds goals (`Dose <= 0`, `Volume <= 0`, Relative Volume `> 100%`, Absolute Dose `> 200 Gy`).
    5. Relative `%` OAR `D` constraint when Rx has multiple dose levels.
    6. Unconvertible MVS constraint (missing OAR volume in `StructureSet` or `remainingVol <= 0`).
    7. Rx structures missing or empty in `context.StructureSet`, EXCLUDING formula-derivable structures (`PRV`, `Ring`, `-`, `+`, `Eff`, `Uninvolved`, `opt*`, `tmp`, `PTV*` when base GTV/CTV/ITV exist, `LiverEff`/`Liver-GTVs` when `Liver` exists, `LungsEff`/`Lungs-GTVs` when `Both_lungs` or both `Lung_L` & `Lung_R` exist, and any of the 7 composite paired organs when both its Left & Right components exist).
  - Do NOT display harmless notices (`[OAR] -> No constraint` or unlisted OAR catalog fallback to `Generic healthy tissue`) in the Pre-Check banner.
  - Duplicate OAR Handling on export: SKIP the duplicate OAR entry completely (do NOT write a second structure and do NOT export the duplicate entry's constraints) and log an `[Error]` in the Export Summary so the XML remains 100% Ethos-importable.
- Inspect BOTH `rx.Targets` and `rx.TargetConstraintsWithoutTargetLevel`.
- Strict Target Dose/Fraction Rule: Every Target/PTV that has constraints MUST have a valid prescribed Dose and Number of Fractions in Rx. If missing, SKIP that target and its constraints (do NOT write to XML), warn the user, and CASCADE-SKIP any `[Formula]` that directly or indirectly depends on it.
- Duplicate Constraint Filter: Deduplicate identical constraint rows per structure.
- Target DVH Axis Mapping & Automatic Coverage Upgrade (ARIA 18.1 runtime):
  - For `MinimumDvhDose` / `MaximumDvhDose`, `Value1` = Volume and `Value2` = Dose.
  - For ALL targets: if Rx lists `V100% >= 95%` (`MinimumDvhDose`, `Value1 = 95%`, `Value2 = 100%`) or `V95% >= 95%`, automatically upgrade to:
    - `<ClinicalGoal>`: `VolumeDose`, `<Qualifier>ShouldBeMore</Qualifier>`, `<Volume>98 Relative</Volume>`, `<Dose>100` (or `95`) `Relative</Dose>`
    - `<AcceptableVariation>`: `VolumeDose`, `<Qualifier>ShouldBeMoreOrEqual</Qualifier>`, `<Volume>95 Relative</Volume>`, `<Dose>100` (or `95`) `Relative</Dose>`
  - For any other target constraints, export whatever Rx lists verbatim.

=== 2. STRUCTURE NAMING, 7 PAIRED ORGANS, UNITS & CONSTRAINT PARSING ===
- Case-insensitive matching throughout.
- Name sanitization: Trim leading/trailing spaces; replace internal spaces with `_`.
- Leading-Dot Decimal Normalization: Automatically prepend `0` before any leading-dot number in Rx constraints and formulas (e.g., `D.01 cc < .5 Gy` -> `D0.01cc < 0.5Gy`, `.01-.03cc` -> `0.01-0.03cc`, `.3cm` -> `0.3cm`).
- Exact 7 Paired Organs (3-Organ Composite Rule vs. 2-Organ `*_each` Rule):
  1. **Kidney:** `Kidney_L` (`7205`, `FMA 3.2`, `Left kidney`), `Kidney_R` (`7204`, `FMA 3.2`, `Right kidney`), `Both_kidneys` (`264815`, `FMA 3.2`, `Both kidneys`)
  2. **Lung:** `Lung_L` (`7310`, `FMA 3.2`, `Lung left`), `Lung_R` (`7309`, `FMA 3.2`, `Lung right`), `Both_lungs` (`68877`, `FMA 3.2`, `Both lungs`)
  3. **Parotid:** `Parotid_L` (`59798`, `FMA 3.2`, `Parotid left`), `Parotid_R` (`59797`, `FMA 3.2`, `Parotid right`), `Both_parotids` (`320436`, `FMA 3.2`, `Both parotids`)
  4. **Breast:** `Breast_L` (`321497`, `FMA 3.2`, `Breast left`), `Breast_R` (`321496`, `FMA 3.2`, `Breast right`), `Both_breasts` (`268893`, `FMA 3.2`, `Both breasts`)
  5. **Femur:** `Femur_L` (`32843`, `FMA 3.2`, `Femur head & neck left`), `Femur_R` (`32842`, `FMA 3.2`, `Femur head & neck right`), `Both_femurs` (`Femurs`, `99VMS_STRUCTCODE 1.0`, `Set of femurs`)
  6. **Hippocampus:** `Hippocampus_L` (`275024`, `FMA 3.2`, `Hippocampus left`), `Hippocampus_R` (`275022`, `FMA 3.2`, `Hippocampus right`), `Hippocampi` (`275020_Both`, `99VMS_STRUCTCODE 1.0`, `Hippocampi`)
  7. **Cochlea:** `Cochlea_L` (`60203`, `FMA 3.2`, `Left cochlea`), `Cochlea_R` (`60202`, `FMA 3.2`, `Right cochlea`), `Cochleas` (`60201_Both`, `99VMS_STRUCTCODE 1.0`, `Cochleas`)
  - **Combined** (plural or `*combine*` or `Both_*`, e.g., `Kidneys`, `Kidneys*combine*`, `Lungs`, `Parotids`, `Breasts`, `Femurs`, `Hippocampi`, `Cochleas`): Create **3 organs** (Left, Right, and Composite), apply Rx constraints to the Composite ONLY, and NEVER emit `<ContouringProtocol>` on any of the 7 Ethos built-in composite OARs.
  - **Each** (`*_each` or `*each*`, e.g., `Kidney_each`, `Kidneys*each*`, `Lung_each`, `Parotid_each`, `Breast_each`, `Femur_each`, `Hippocampus_each`, `Cochlea_each`): Create **2 organs** (Left and Right ONLY; do NOT create the Composite), and duplicate Rx constraints to both Left and Right.
  - Do NOT include Optic Nerve, Eye, Lacrimal, Lens, or Submandibular in the paired-organ list (keep their individual L/R FMA codes in the regular OAR catalog).
- Rx Typo Aliases & Auto-Formulas:
  - `SpineCanal` / `Spine_Canal` -> `SpinalCanal` (`Code=9680`, `FMA 3.2`, `Spinal canal`), preserving sanitized Rx `<Name>` (e.g., `SpineCanal`).
  - `Cord` -> `Spinal Cord` (`Code=7647`, `FMA 3.2`, `Spinal cord`), preserving `<Name>Cord</Name>`. Align derived names like `Cord+5mm` / `CordPRV` with `SpinalCord+5mm` / `SpinalCordPRV`.
  - `LiverEff` / `Liver-GTVs`: preserving Rx `<Name>`. If no user formula is provided, auto-generate `Liver - GTVs - CTVs - ITVs`.
  - `LungsEff` / `LungEff` / `Lungs-GTVs` / `Lung-GTVs`: preserving Rx `<Name>`. If no user formula is provided, register `Lung_L` and `Lung_R` and auto-generate `Union(Lung_L, Lung_R) - GTVs - CTVs - ITVs` (matching `LU TBD color test V2.xml`).
  - Formula-defined Rx structures (e.g., `Cord+5mm = Cord + 5 mm`): pre-collect `[Formula]` LHS keys before registering Rx OARs so they immediately register as `Generic healthy tissue` in `<ControlRegions>` without triggering Ethos OAR catalog warnings.
- Dose Unit Conversion: Uniformly convert ALL absolute doses (`Gy` or `cGy`) to **Gy** in Ethos XML (`<FractionDoseGy>` and `<Dose><Unit>Absolute</Unit>`).
- Decimal Truncation: Truncate (do NOT round) all numeric constraint values (dose & volume) to at most **2 decimal places** (e.g., `0.035` -> `0.03`).
- Standard OAR Constraints: `MaximumDose` and `MaximumMeanDose` (strictly numeric; absolute Gy).
- FreeText OAR Constraints:
  - Ignore spaces inside constraint strings; normalize leading-dot decimals (`D.01 cc` -> `D0.01cc`).
  - Allowed format: `${Type}${number}${unit} < ${number}${unit}` (supports right-side range `yy-zz` mapped to `<ClinicalGoal>` + `<AcceptableVariation>`, plus `max < ...` / `mean < ...`).
  - `${Type}`: `D` (DoseVolume), `V` (VolumeDose), `MVS` (converted to DoseVolume).
  - Units:
    - `V`: left = `Gy`/`cGy`, right = `%`/`cc`.
    - `D`: left = `cc`, right = `Gy`/`cGy`/`%`. `%` is allowed ONLY when Rx has a single distinct dose level, always converted to absolute Gy (e.g., 5000 cGy Rx + `Aorta D0.5cc < 105%` -> `D0.5cc < 52.5Gy`); if Rx has multiple dose levels, skip and log an error.
  - MVS Conversion (Ethos does NOT natively support MVS):
    - Support `mvs900cc < >1200cGy`, `mvs900cGy < >1200cc`, `mvs900cc < 1500cGy`, `mvs900cGy < 1500cc` (strip `>` for MVS only; support `Gy` and right-side ranges).
    - Look up OAR volume (`Structure.Volume` in cc) in active `context.StructureSet`.
    - Fallbacks when derived/composite OAR is not contoured in `StructureSet` (kidneys, lungs, liver):
      - `Both_kidneys`: sum `Kidney_L.Volume + Kidney_R.Volume`.
      - `Both_lungs`: sum `Lung_L.Volume + Lung_R.Volume`.
      - `Liver-GTVs` / `LiverEff`: compute read-only volume `Liver.Volume - Vol(Liver ∩ Union(SubtractedTargets))` via `Structure.GetSegmentProfile` inside the 3D bounding-box intersection.
      - `Lungs-GTVs` / `LungsEff`: compute read-only volume using `Both_lungs` (or `Lung_L` + `Lung_R`) minus voxel overlap with subtracted targets.
    - Compute `remainingVol = oarVol - sparedVol` (truncated to 2 decimals) and export as `D{remainingVol}cc < {dose}Gy` (`DoseVolume`). Do NOT print `[Info]` conversion notices. If OAR volume cannot be resolved or `remainingVol <= 0`, skip & warn.
  - Strict Character Validation: Reject any FreeText constraint containing characters outside letters, digits, `.`, `%`, `-`, spaces (plus `>` ONLY for MVS).
  - Empty OARs (ignoring ARIA blank ghost rows): log `[OARName] -> No constraint` in final summary.
- Fixed Ethos Phase & ContourRing Defaults (NOT exposed as UI checkboxes; user can edit in Ethos after import):
  - `Adaptive="true"`, `Stereotactic="true"`, `Normalization="NoNormalization"`, `AutoGenerateContourRing=true`.

=== 3. UNIFIED WPF CONFIGURATION WINDOW, DRY-RUN VALIDATION & USER INPUT TAGS ===
- Show ONE unified WPF window for the selected Draft Rx (NO checkboxes, NO `[Priorities]` wrapper tag):
  - Row 0: Collapsible amber Rx Pre-Check `Expander` banner (hidden when 0 issues).
  - Row 1: Read-only `Draft Prescription Reference` panel (`Height = 165`, resizable).
  - Row 2: Horizontal `GridSplitter` (`Height = 6`) for resizing Reference vs. Editor.
  - Row 3: Multi-line text editor with simplified default template containing `[Anatomy]`, `[P1]`, `[P2]`, `[P3]`, `[RP]`, `[Formula]` (all starting BLANK). Ignore `<!-- ... -->` comments; users may freely delete comments or unused optional tags.
  - Row 4: Collapsible inline Validation Feedback `Expander` panel (hidden by default; expands red on fatal `[Anatomy]` error, amber on skippable priority/formula warnings, green on clean `Check Input`).
  - Row 5: Action bar — Left: **`Help / Examples`** (opens non-modal side-by-side reference window with full Anatomy list, Priorities, and Formula syntax/examples); Right: **`Check Input`**, **`Skip Invalid & Export`** (visible only when 0 fatal errors and >0 skippable warnings; auto-hides on any text edit), **`Generate Ethos XML`**, **`Cancel`**.
- Full In-Memory Dry-Run Validation (`RunFullInputDryRun`):
  1. **Fatal (hard-block):** ONLY `[Anatomy]` missing, duplicated, empty, or invalid format (`Region, Site, Laterality`).
  2. **Skippable (fix inline OR click `Skip Invalid & Export`):**
     - `[P1]`–`[P4]` items not listed in Rx (`[RP]` is exempt and auto-creates Report-Only structures without constraints).
     - `[Formula]` syntax errors, malformed subtraction hyphen spacing, invalid margin precision (`cm` max 1 decimal; `mm` integers only), unknown RHS targets (`GTV*`/`PTV*`/`ITV*`/`IGTV*`/`CTV*` not found in active `StructureSet` via case-insensitive exact match, Rx, or earlier formula LHS), unmatched iterative `PTV[i]` formulas.
     - Full dry-run of every surviving formula through `FormulaParser`, `TryNormalizeIntersectionForEthos`, `ValidateEthosArithmeticTree`, and `IsBuiltInEthosDerivedOar` so 100% of formula errors surface before saving XML.
     - Return `FilteredNotes` containing ONLY valid priority rules & valid formulas so `Skip Invalid & Export` always yields a 100% Ethos-importable XML without leaking typo structures.
     - Unknown non-target OARs on RHS (e.g., `FingerPRV = Finger + 0.3 cm`) remain allowed and create `Generic healthy tissue` with a warning in the final Export Summary.
- Priorities rules:
  - `<Priority>` = 1–4 with sequential `<PriorityWithinGroup>` starting at 1 per group; `[RP]` omits both.
  - Default priority when unlisted: **Targets default to Priority `2`**; **OARs/ControlRegions default to Priority `4`**.
  - Paired-organ priority keywords:
    - `*_each` (`Kidney_each`, `Lung_each`, `Parotid_each`, `Breast_each`, `Femur_each`, `Hippocampus_each`, `Cochlea_each`) matches ONLY Left (`_L`) and Right (`_R`).
    - Plural/combined (`Kidneys`, `Lungs`, `Parotids`, `Breasts`, `Femurs`, `Hippocampi`, `Cochleas`) matches ONLY the composite organ (`Both_kidneys`, `Both_lungs`, `Both_parotids`, `Both_breasts`, `Both_femurs`, `Hippocampi`, `Cochleas`).
  - Also support `Targets`, `PTVs`, `GTVs`, `CTVs`, plus verified OAR alias matching.
  - Structures listed in `[RP]` not appearing in Rx/Formula are created without constraints (respecting single-instance OAR uniqueness).

=== 4. FORMULA PARSER & ETHOS 4-CASE ARITHMETIC RULES ===
- Strictly validate every `<ContouringProtocol>` against Ethos's 4 UI-supported cases:
  1. Case Margin: `<Margin>` or `<AnisotropicMargin>` wrapping a SINGLE `<Structure>` (optionally intersected with `Body` at root).
  2. Case Wall: `<Wall>` (`<InnerWallValue>`, `<OuterWallValue>`) wrapping a SINGLE `<Structure>` (optionally intersected with `Body` at root).
  3. Case Intersection: `<Intersection>` of TWO single `<Structure>` operands.
  4. Case Combination: Left-associative `<Union>`/`<Subtraction>` chain whose leaves are ONLY single `<Structure>` or symmetric `<Margin>(<Structure>)`, optionally intersected with `Body` (or `Margin(Body)`) at the ROOT only.
- BODY Intersection Policy: Do **NOT** auto-append `&& BODY` to regular formulas; **ONLY `ContourRing`** automatically intersects with `BODY`.
- Compound Intersection Decomposition: When a formula uses `&&` on compound operands (e.g., `PTV3000_Pancrs = (GTV5000_Pancrs + 0.3 cm) && (bowel_PRV + stomach_PRV)`), decompose each non-structure operand into a validated helper ControlRegion named `tmp`, `tmp1`, `tmp2`, ... (reusing identical helper expressions) so the top-level `<Intersection>` always wraps two plain `<Structure>` operands and never crashes Ethos.
- Margin rules: **integer mm ONLY** (`FormatIntMm`); `cm` allows at most 1 decimal place (converted to integer mm); `mm` allows no decimal point. `AnisotropicMargin` (`L/R/A/P/S/I`, DICOM HFS: `-X=R, +X=L, -Y=A, +Y=P, -Z=I, +Z=S`) and `AxisSymmetric` (`Lat/AP/SI`) strictly positive; symmetric `Margin` and `Wall`/`Ring` (`Inner < Outer`) support pos/zero/neg; reject margins on compound expressions; flatten `A - (B + C)` and `A + (B + C)` left-associatively.
- Subtraction hyphen rule: Require spaces on BOTH sides of `-` for subtraction; skip & warn if space is on only one side.
- Single-structure alias: Map inline without emitting a bare `<Structure>` `<ContouringProtocol>`.
- Group & Iterative Macros:
  - `GTVs` (`GTV*` + `ITV*`/`IGTV*`; fallback `CTV*`), `CTVs` (`CTV*`), `Targets` (all targets), `PTVs` (`PTV*` only).
  - Iterative `[i]`: `PTV[i] = GTV[i] + 3mm` or `PTV[i] = CTV[i] + 0.4 cm` matches every valid Rx target sharing the exact suffix with a corresponding source target in Rx, active `StructureSet`, or earlier formula LHS.
- Special `ContourRing` Rule (All PTVs combined):
  - Always `AxisSymmetric` margin (Lat = 3 cm, AP = 3 cm, SI = 2 cm) of ALL valid **PTVs** `& BODY`.
  - If 1 PTV: directly `Intersection(AnisotropicMargin(PTV1, 30, 30, 20, 30, 30, 20), Body)`.
  - If >1 PTVs: first create ControlRegion `AllPTVs_Union` (left-associative `Union` of all PTVs — Case Combination), then `ContourRing` = `Intersection(AnisotropicMargin(AllPTVs_Union, 30, 30, 20, 30, 30, 20), Body)` (Case Margin).
  - Default Objective: Always add a Report-Value-Only `MaximumDose` objective for `ContourRing` in `<PhaseOARObjectives>` (`<Type>MaximumDose</Type>`, `<Volume><Value>0</Value><Unit>Absolute</Unit></Volume>`, omitting `<Qualifier>`, `<Dose>`, `<Priority>`, `<PriorityWithinGroup>`).

=== 5. ETHOS XML STRUCTURE, VERIFIED CODE CATALOG, UNIQUENESS, COLORS & IMPORT SAFETY ===
- `<DisplayName>` & default SaveFileDialog filename:
  - Format: `z_{MRN}_{Last3}_{Site}{Lat}_{HighestPTVGy}Gy` (`Last3` = first 3 letters of `Patient.LastName` uppercase; `Lat` = `L`/`R`/`B` or omitted if `None`; `HighestPTVGy` = highest total prescribed dose in Gy among valid PTVs).
- `<Laterality>`: Emit for `Left`, `Right`, `Bilateral`; omit completely when `None`.
- `<Notes>`: Leave blank / omit `<Notes>`.
- Structure Codes, Categories & Single-Instance Validation:
  - Always follow `<Code>`, `<Schema>`, `<SchemaVersion>`, `<Meaning>` from the attached Ethos XMLs when overlapping (`FMA` -> `3.2`, `99VMS_STRUCTCODE` -> `1.0`, `SRT` / `RADLEX` -> `<SchemaVersion />`).
  - Use **Femur head & neck left/right** (`32843`/`32842`) ONLY — do NOT use `Femur whole left/right` (`24475`/`24474`).
  - NO `PRV` (`Planning organ-at-risk volume`) code anywhere: ALL PRVs, formula-derived ControlRegions, and unlisted OARs use `Code=HealthyTissue`, `Schema=99VMS_STRUCTCODE`, `SchemaVersion=1.0`, `Meaning=Generic healthy tissue`.
  - ControlRegion routing:
    - Name containing `Pacemaker`: `<ControlRegions>`, `SRT`, `A-11100`, `<SchemaVersion />`, `Pacemaker` (multiple allowed).
    - Name containing `Marker` or `Fiducial`: `<ControlRegions>`, `RADLEX`, `RID49905`, `<SchemaVersion />`, `Markers` (multiple allowed).
    - `Bowel bag` / `BowelBag`: `<ControlRegions>`, `SRT`, `R-FE3B6`, `<SchemaVersion />`, `Bowel bag` (max 1 allowed).
    - `Unidentified structure`: `<ControlRegions>`, `99VMS_STRUCTCODE`, `NormalTissue`, `1.0`, `Unidentified structure` (multiple allowed).
    - All other formula-derived or unlisted structures: `<ControlRegions>`, `99VMS_STRUCTCODE`, `HealthyTissue`, `1.0`, `Generic healthy tissue` (multiple allowed).
  - Verified Ethos OAR Catalog (89 OAR codes; each allowed at most ONCE in XML; duplicates flagged in Pre-Check banner and skipped with post-script error):
    - **Body / Bone (FMA 3.2):** `5018` (`Bones`), `16580` (`Bony pelvis` / Pelvic Bones).
    - **Head & Neck:** `50801` (`Brain`), `79876` (`Brainstem`), `275024` (`Hippocampus left`), `275022` (`Hippocampus right`), `12515` (`Left eyeball` / Eye_L), `12514` (`Right eyeball` / Eye_R), `59103` (`Left lacrimal gland`), `59102` (`Right lacrimal gland`), `58243` (`Left lens`), `58242` (`Right lens`), `62045` (`Optic chiasm`), `50878` (`Left optic nerve`), `50875` (`Right optic nerve`), `60203` (`Left cochlea`), `60202` (`Right cochlea`), `59815` (`Lips`), `52748` (`Mandible`), `20292` (`Oral cavity`), `59798` (`Parotid left`), `59797` (`Parotid right`), `320436` (`Both parotids`), `7647` (`Spinal cord`), `9680` (`Spinal canal`), `59803` (`Submandibular gland left`), `59802` (`Submandibular gland right`), `9603` (`Thyroid gland`), `55476` (`Supraglottic part of larynx`), `55414` (`Glottis`), `46620` (`Constrictor muscle of pharynx`), `46621` (`Superior pharyngeal constrictor`), `46622` (`Middle pharyngeal constrictor`), `46623` (`Inferior pharyngeal constrictor`) [all FMA 3.2]; `275020_Both` (`Hippocampi`, `99VMS_STRUCTCODE` 1.0), `60201_Both` (`Cochleas`, `99VMS_STRUCTCODE` 1.0).
    - **Thorax:** `3734` (`Aorta`), `321497` (`Breast left`), `321496` (`Breast right`), `268893` (`Both breasts`), `26660` (`Bronchial tree` / PBT), `7405` (`Main bronchus`), `7131` (`Esophagus`), `7088` (`Heart`), `7310` (`Lung left`), `7309` (`Lung right`), `68877` (`Both lungs`), `66326` (`Pulmonary artery`), `4720` (`Superior vena cava` / SVC), `10951` (`Inferior vena cava` / IVC), `7394` (`Trachea`), `50060` (`Chest wall`), `25559` (`Left lateral chest wall`), `25558` (`Right lateral chest wall`), `71331` (`Set of ribs`), `264793` (`Set of left ribs`), `264792` (`Set of right ribs`) [all FMA 3.2]; `T-D3219` (`Great vessels of the heart`, SRT, empty SchemaVersion).
    - **Abdomen & Bowel:** `7206` (`Duodenum`), `7197` (`Liver`), `7198` (`Pancreas`), `7148` (`Stomach`), `7205` (`Left kidney`), `7204` (`Right kidney`), `264815` (`Both kidneys`), `7196` (`Spleen`), `7202` (`Gall bladder`), `66645` (`Portal vein`), `7199` (`Bowel`), `7201` (`Large bowel`), `7200` (`Small bowel`), `14548` (`Sigmoid colon`), `14543` (`Colon`), `14545` (`Large bowel - ascending colon`), `14546` (`Transverse colon`), `14547` (`Large bowel - descending colon`) [all FMA 3.2]; `7200-7206` (`Small bowel non-duodenum`, `99VMS_STRUCTCODE` 1.0).
    - **Pelvis:** `19386` (`Seminal vesicle`), `19614` (`Penile bulb`), `9600` (`Prostate`), `14544` (`Rectum`), `15900` (`Urinary bladder`), `15703` (`Anal canal`), `19667` (`Urethra`), `17558` (`Uterus`), `32843` (`Femur head & neck left`), `32842` (`Femur head & neck right`) [all FMA 3.2]; `19386_Proximal` (`Proximal seminal vesicle`, `99VMS_STRUCTCODE` 1.0), `Femurs` (`Set of femurs`, `99VMS_STRUCTCODE` 1.0).
- Fixed Colors (32-bit unsigned ARGB) + Dynamic Random Pool:
  - Fixed: Gross/Internal target volume `4294901760`, Clinical target volume `4294934528`, ALL Planning target volumes (Magenta) `4294902015`, Liver `4278255360`, Stomach `4278255615`, Spinal cord / Spinal canal `4280929327`, Bowel / Large bowel / Small bowel `4286595136`, Duodenum `4294967040`, ContourRing `4294934720`.
  - Remaining OARs/ControlRegions pick randomly from the color pool excluding colors already used in the current Rx.
- Ethos Import Safety Validation:
  1. Single-Instance OAR Check: Never emit two structures sharing the same code unless the code is `HealthyTissue`, `A-11100` (`Pacemaker`), `NormalTissue` (`Unidentified structure`), or `RID49905` (`Markers`).
  2. Built-In Composite OAR Protection: Never emit `<ContouringProtocol>` on `Both kidneys` (`264815`), `Both lungs` (`68877`), `Both parotids` (`320436`), `Both breasts` (`268893`), `Set of femurs` (`Femurs`), `Hippocampi` (`275020_Both`), or `Cochleas` (`60201_Both`), and always auto-register their Left and Right component OARs.
  3. Goal Bounds Check (`Dose > 0`, `Volume > 0` for `DoseVolume`/`VolumeDose`, Relative Volume `<= 100%`).
  4. Absolute Dose Sanity Cap (`<= 200 Gy`).
  5. Always emit `<MotionManagement IsEnabled="false" />`.
  6. Omit `<PhaseOARObjectives>` if empty.
  7. `<PrescribedSessions>`: `Session Id="1"..N` referencing Phase `1` with `<Imaging>None</Imaging>`.

=== 6. SAVE DIALOG, MESSAGES & ASSEMBLY METADATA ===
- Prompt `SaveFileDialog` for the selected Draft Rx.
- Suppress ALL `[Info]` messages (including MVS conversion logs, auto-formula notices, and Priority-only notices).
- At the end, show ONE scrollable WPF **Export Summary** window (`ShowExportSummaryDialog`) with a **`Copy Summary`** button listing the exported file path and ONLY genuine numbered warnings/errors/skipped items (`1.`, `2.`, `3.`, ...).
- Header & assembly metadata (placed in `Rx2EthosAdaptive.cs`):
  - Copyright: `Copyright (c) 2026 Xueyan Lu. All rights reserved.` | Company: `""` (empty) | Author: `Xueyan Lu`
  - Include a clear `DISCLAIMER` stating the script is provided "AS IS" without warranty, is not a medical device, and whoever uses it assumes sole and full responsibility for verifying outputs and for all clinical results.
  - History: `v1.0.0.1 - 2026-11-20 - Initial Release.`
  - `[assembly: AssemblyTitle("Rx2EthosAdaptive")]`
  - `[assembly: AssemblyDescription("Exports Aria Draft Prescriptions to Ethos Adaptive Template xml files")]`
  - `[assembly: AssemblyCompany("")]`
  - `[assembly: AssemblyProduct("Ethos Adaptive Template xml files")]`
  - `[assembly: AssemblyCopyright("Copyright © 2026 Xueyan Lu")]`
  - `[assembly: AssemblyVersion("1.0.0.1")]` / `AssemblyFileVersion("1.0.0.1")` / `AssemblyInformationalVersion("1.0.0.1")`
```