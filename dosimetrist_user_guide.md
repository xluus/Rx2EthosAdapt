# Rx2EthosAdaptive — Dosimetrist User Guide (v1.0.0.1)

**Rx2EthosAdaptive** is a read-only Eclipse script that converts an ARIA **Draft** prescription into an **Ethos Adaptive Template XML** file ready for direct import into Ethos. It automatically translates doses, OAR codes, target coverage goals, MVS constraints, colors, and structure formulas—while never modifying anything in Eclipse or ARIA.

---

## Before You Start

1. Open the patient in **Eclipse** with the planning **CT and active StructureSet** loaded (needed to verify contours and calculate MVS volumes).
2. Confirm the physician's prescription in ARIA is in **Draft** status (any technique is accepted; Approved prescriptions are ignored).
3. Launch **Rx2EthosAdaptive** from **Tools → Scripts**.

---

## Step-by-Step Workflow

### Step 1: Select the Prescription *(only if multiple Draft Rx exist)*
- If the patient has **only 1 Draft prescription**, the script opens the main configuration window directly.
- If the patient has **more than 1 Draft prescription**, a picker window appears. Select **one** prescription and click **Export Selected Rx** (or double-click it). Each export creates one XML file for one prescription.
- *(If the prescription is missing a valid Number of Fractions, the script will stop immediately so you can fix it in ARIA first.)*

### Step 2: Review the Main Configuration Window
Everything happens in **one unified window**:

1. **Top Pre-Check Banner *(shown only if Rx issues are detected)*:** A yellow collapsible banner highlights any issues in the Draft Rx or Eclipse StructureSet (missing target doses, duplicate OARs, unreadable constraints, or missing contours). You can click **Cancel** to fix the Rx first, or continue—invalid/duplicate Rx items will be safely skipped so the XML remains importable.
2. **Draft Prescription Reference (Read-Only):** Shows Targets, OARs, Fractions, and Notes. Drag the horizontal bar below it to resize.
3. **Configuration Editor:** Fill out `[Anatomy]`, `[P1]`–`[RP]`, and `[Formula]`. Click **`Help / Examples`** in the bottom-left corner at any time to open a side-by-side reference sheet.
4. **Inline Validation Panel *(bottom, expands only when needed)*:**
   - Click **`Check Input`** to test your priorities and formulas before exporting, or click **`Generate Ethos XML`** directly.
   - If **`[Anatomy]`** is missing or invalid, a red banner explains how to fix it (required for Ethos).
   - If any **`[P1]`–`[P4]`** or **`[Formula]`** line has an issue (typo, invalid margin decimal, unsupported Ethos formula), a yellow banner lists every issue while keeping your text intact. You can either **fix it above** and click **`Generate Ethos XML`** again, or click **`Skip Invalid & Export`** to skip only the flagged lines and export the rest as a valid Ethos XML.

> **Good to know:**
> - **Only `[Anatomy]` is required.** You may leave `[P1]`, `[P2]`, `[P3]`, `[RP]`, and `[Formula]` blank—or even delete unused tags and `<!-- ... -->` comments.
> - **Your text is never lost on an error.**

---

## How to Fill Out Each Section

### 1. `[Anatomy]` *(Required — 1 line only)*
Enter **Region, Site, Laterality** (`Left`, `Right`, `Bilateral`, or `None`) separated by commas:

```text
[Anatomy] Abdomen, Liver, None
```

Common examples *(type after `[Anatomy]` for live alphabetical autocomplete; full 30-item list in **`Help / Examples`**)*:
- `Head and Neck, Other Head and Neck, Bilateral`
- `Thorax, Lung, Left` | `Thorax, Lung, Right` | `Thorax, Breast, Left` | `Thorax, Other Thorax, None`
- `Abdomen, Liver, None` | `Abdomen, Pancreas, None` | `Abdomen, Kidney, Left` | `Abdomen, Adrenal Gland, Right`
- `Pelvis, Prostate, None` | `Pelvis, Other Pelvis, None`

---

### 2. `[Formula]` *(Optional)*
Write one formula per line using `NewName = Expression`. Start typing any structure name for live autocomplete from Rx (catalog XML names), active StructureSet, prior formula LHS, and built-in macros (`Tab`/`Enter` to accept, `Esc` to close, `Ctrl+Space` to show all). Distances must be **whole numbers (integers) in `mm`** (e.g., `3 mm`), or **up to 1 decimal place in `cm`** (e.g., `0.3 cm` → `3 mm`).

| Operation | Example | Notes |
|---|---|---|
| **Expand / Shrink** | `BowelPRV = Bowel + 3 mm`<br>`PTV5500_Liver = PTV5000_Liver - 1 cm` | Positive, zero, or negative margins |
| **6-Sided Margin** | `AsymMargin(Bowel, L=2mm, R=3mm, A=1mm, P=2mm, S=1mm, I=2mm)` | Positive values only |
| **Axis Margin** | `AxisSymMargin(PTV, Lat=3cm, AP=3cm, SI=2cm)` | Positive values only |
| **Ring / Wall** | `Ring(PTV, -5mm, 8mm)` | Inner value must be smaller than outer value |
| **Union (`+`)** | `GI_PRV = BowelPRV + StomachPRV` | Combines structures |
| **Subtraction (` - `)** | `Liver-GTVs = Liver - GTVs`<br>`PTV5000_Pancrs = (GTV5000_Pancrs + 0.4 cm) - (BowelPRV + StomachPRV)` | **Important:** Always put spaces on **both sides** of `-` for subtraction! |
| **Intersection (`&&`)** | `PTV3000_Pancrs = (GTV5000_Pancrs + 0.3 cm) && (BowelPRV + StomachPRV)` | Complex intersections auto-create helper structures (`tmp`, `tmp1`, ...) so Ethos opens safely |
| **All PTV/GTV Pairs** | `PTV[i] = GTV[i] + 3mm` | Automatically expands to every matching pair (e.g., `PTV5000_Liv = GTV5000_Liv + 3mm`) |
| **Group Macros** | `GTVs`, `PTVs`, `CTVs`, `Targets`, `BODY` | `GTVs` includes all GTVs & ITVs (falls back to CTVs if none exist) |

**Formula Rules to Remember:**
- **Targets on the right side are checked:** Any `GTV*`, `PTV*`, `ITV*`, or `CTV*` on the right side of `=` must match an existing structure in Eclipse (exact name, case-insensitive), exist in the Rx, or be created by an earlier formula line. Misspelled targets are flagged right away.
- **OARs on the right side are created automatically:** If the Rx has `BowelPRV` but not `Bowel`, writing `BowelPRV = Bowel + 3 mm` automatically adds `Bowel` to the template. Unrecognized OAR names (not in the Ethos OAR catalog) are created as `Generic healthy tissue` with a notice in the final summary.
- **Cropping to `BODY`:** Regular formulas are **not** automatically cropped to `BODY` (add `& BODY` explicitly if needed). Only `ContourRing` automatically crops to `BODY`.

---

### 3. Priorities: `[P1]`, `[P2]`, `[P3]`, `[P4]`, `[RP]` *(Optional)*
List structures separated by commas under `[P1]`, `[P2]`, `[P3]`, `[P4]`, or `[RP]` (Report Only). Live autocomplete suggests structures from Rx, active StructureSet, `[Formula]` LHS, and priority group shortcuts:

```text
[P1] Bowel, BowelPRV, Stomach, StomachPRV, Duodenum, DuodenumPRV, Spinal Canal
[P2]
[P3] Aorta, Chestwall, Kidneys, Kidney_each, Liver-GTVs
[P4]
[RP]
```

- **Automatic defaults (if unlisted):**
  - Unlisted **Targets** → **Priority 2**
  - Unlisted **OARs / PRVs** → **Priority 4**
- **Rx check for `[P1]`–`[P4]`:** Every structure typed under `[P1]`–`[P4]` is checked against the Rx (catching typos immediately).
- **`[RP]` (Report Only):** Exports with no optimization priority. You can also list structures here that are *not* in the Rx—they will be added to the template without constraints.
- **Recommended Paired Organ Names:**
  - Kidney: `Kidney_L`, `Kidney_R`, `Kidney_each`, `Both Kidneys`
  - Lung: `Lung_L`, `Lung_R`, `Lung_each`, `Both Lungs`
- **Group shortcuts:**
  - `Targets`, `PTVs`, `GTVs`, `CTVs`, `ITVs`
  - **Combined paired organs (plural)** — matches the combined organ *only*:
    `Kidneys`, `Lungs`, `Parotids`, `Breasts`, `Femurs`, `Hippocampi`, `Cochleas`
  - **Individual paired organs (`_each`)** — matches Left and Right *only* (exports `*_L` and `*_R`):
    `Kidney_each`, `Lung_each`, `Parotid_each`, `Breast_each`, `Femur_each`, `Hippocampus_each`, `Cochlea_each`

---

### Step 3: Save the XML & Review the Export Summary
- Choose where to save the file. The default filename follows clinic convention:
  `z_{MRN}_{First3OfLastName}_{Site}{L/R/B}_{HighestPTVGy}Gy.xml`
  *(Example: `z_12346576_XUL_Liver_50Gy.xml`)*
- After saving, the **Export Summary** window lists the saved file path and any warnings or skipped items. Click **`Copy Summary`** if you want to paste the checklist into a note while finishing setup in Ethos.

---

## What the Script Handles Automatically

- **ContourRing:** Automatically generated using an axis-symmetric margin (`3 cm` Lat, `3 cm` AP, `2 cm` SI) around all PTVs cropped to `BODY`, with a default **Report-Only `Dmax`** objective.
- **Target Coverage Upgrade:** Whenever the Rx specifies **`V100% >= 95%`** or **`V95% >= 95%`** for any target, the script automatically sets:
  - **Clinical Goal:** `> 98%`
  - **Acceptable Variation:** `>= 95%`
  *(All other target constraints are exported exactly as written in the Rx.)*
- **7 Paired Organs (Combined vs. Individual):**
  Supported for **Kidney, Lung, Parotid, Breast, Femur (head & neck), Hippocampus, and Cochlea**:
  - **Combined** in Rx (e.g., `Kidneys`, `Kidneys_Combined`, `Lungs`, `Parotids`, `Breasts`, `Femurs`, `Hippocampi`, `Cochleas`) → Creates **3 organs** (Left, Right, and Combined) and places the constraints on the Combined organ.
  - **Each** in Rx (e.g., `Kidney_each`, `Kidneys (each)`, `Lung_each`) → Creates **2 organs** (Left and Right only) and applies the constraints to both sides.
- **Auto-Derived `Liver-GTVs`, `Lungs-GTVs` & `CHBT`:** If the Rx includes `Liver-GTVs` / `LiverEff`, `Lungs-GTVs` / `LungsEff`, or `CHBT` / `CentralHepatoBiliaryTract` / `CentralHepatoBiliaryTract(CHBT)` and you do not enter a custom formula, the script automatically creates the derivation formula (`CHBT` is standardized to `CHBT = Portal_Vein + 1.5 cm` and registers `Portal_Vein`).
- **MVS Constraint Conversion:** Automatically converts MVS (Minimum Volume Spared) constraints (such as `mvs700cc < 1300cGy`) into Ethos `D(vol)cc` goals using volumes from Eclipse, including exact read-only overlap calculations for `Liver-GTVs` and `Lungs-GTVs` even if they are not contoured yet.
- **Units, Decimals & Typos:** Converts all `cGy` doses to `Gy`, fixes leading-dot decimals (`D.01 cc` → `D0.01cc`), truncates values to 2 decimal places, and recognizes common Rx shorthands (`SpineCanal`, `Cord`, `LiverEff`).
- **Clinic Colors:** Automatically assigns standard colors (PTVs = Magenta, GTV/ITV = Red, CTV = Orange, Liver = Green, Stomach = Cyan, Cord/Canal = Blue, Bowel = Brown, Duodenum = Yellow, ContourRing = Pink) and unique colors for all other organs.

---

## After Importing into Ethos (Quick Checklist)

The script uses standard SBRT Adaptive defaults that you can adjust inside Ethos after import if needed:
1. **Intent / Technique:** Defaults to `Adaptive = On` and `Stereotactic = On`. Turn off Stereotactic for conventional fractionation.
2. **Normalization:** Defaults to `No Normalization`.
3. **Motion Management:** Always exported as `Off` (`IsEnabled="false"`). Turn on manually in Ethos if gating/breath-hold is required.
4. **Warnings from Export Summary:** Manually review or add any constraints/formulas that were skipped or flagged in the final summary.

---

## Common Messages & Quick Fixes

| Message | What It Means & What to Do |
|---|---|
| `Unknown target(s) [...] on RHS` | A `GTV`/`PTV`/`CTV`/`ITV` in your formula does not match Eclipse or the Rx. Check spelling, or click **Skip Invalid & Export** to add it later in Ethos. |
| `[P1] '...' -> Skipped (not listed in Rx)` | A structure in `[P1]`–`[P4]` is not in the Draft Rx. Check spelling against the top reference panel, move it to `[RP]`, or click **Skip Invalid & Export**. |
| `Malformed '-' spacing` | Subtraction had a space on only one side of `-` (e.g., `Liver -GTVs`). Put spaces on **both** sides: `Liver - GTVs`. |
| `... must be an integer in mm` / `exceeds maximum 1 decimal place for cm` | Ethos only supports whole-millimeter margins. Use an integer for `mm` (e.g., `3 mm`) or at most 1 decimal place for `cm` (e.g., `0.3 cm`). |
| `Duplicate OAR in Rx` | Two Rx rows map to the same Ethos OAR (e.g., `Bowel` listed twice). Fix in ARIA Rx, or continue (the duplicate row is skipped safely). |
| `Not in verified Ethos OAR catalog; use Generic healthy tissue instead` | Informational warning—the structure has no built-in Ethos OAR code, so it was safely exported as `Generic healthy tissue` under Control Regions. |
| `Cannot convert MVS ...` | The OAR is missing/empty in Eclipse or its volume is smaller than the spared volume in the Rx. Add the goal manually in Ethos. |
| `Relative '%' OAR dose is not supported when Rx has multiple dose levels` | Percentage OAR doses (e.g., `D0.5cc < 105%`) can only be converted automatically for single-dose-level prescriptions. Convert to Gy in Rx or add manually in Ethos. |

---

*Author: Xueyan Lu*