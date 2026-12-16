// ==============================================================================
// Rx2EthosAdapt.Tests — Copyright (c) 2026 Xueyan Lu (MIT License)
// DISCLAIMER: Provided "AS IS" without warranty of any kind. Not a medical device.
// Users assume sole and full responsibility for testing, validation, independent
// verification, and all clinical results. See Rx2EthosAdaptive.cs and LICENSE.
// ==============================================================================
using System;
using System.Collections.Generic;
using System.Linq;
using System.Xml.Linq;

namespace VMS.TPS
{
    public partial class Script
    {
        private static int _passed;
        private static int _failed;

        [STAThread]
        public static int Main(string[] args)
        {
            Console.WriteLine("Running Rx2EthosAdapt Unit Tests...");
            Console.WriteLine("============================================================");

            // 1. Catalog & OAR Normalization
            RunTest("Catalog: Kidney*(each expands to Kidney_L & Kidney_R", TestCatalogKidneyEachExpansion);
            RunTest("Catalog: Both Lungs expands to Both_lungs with composite pair", TestCatalogBothLungsExpansion);
            RunTest("Catalog: CHBT aliases normalize to CHBT", TestCatalogChbtNormalization);
            RunTest("Catalog: Single-instance OAR uniqueness vs multi-instance ControlRegion", TestCatalogUniquenessGuard);

            // 2. Notes Parser & Anatomy Validation
            RunTest("Notes: ParseUserNotes handles comments, formulas, priorities, and [RP]", TestParseUserNotesWithComments);
            RunTest("DryRun: Missing/invalid [Anatomy] produces FatalErrors", TestDryRunMissingAnatomyFatal);

            // 3. Formula Parser, Margin Precision & Ethos Rules
            RunTest("Formula: Valid symmetric, AsymMargin, AxisSymMargin, and Ring parse cleanly", TestFormulaValidFunctions);
            RunTest("Formula: Fractional mm/cm and missing spaces around subtraction hyphen rejected", TestFormulaInvalidMarginsAndHyphen);
            RunTest("Formula: Ring inner >= outer and AsymMargin 0mm rejected", TestFormulaInvalidRingAndZeroAsym);

            // 4. Dry-Run Validation ([Formula] RHS, [P1]-[P4], [RP])
            RunTest("DryRun: [Formula] flags unknown non-target RHS and unedited Structure placeholder", TestDryRunFormulaUnknownNonTargetRhs);
            RunTest("DryRun: [Formula] flags unknown target RHS and allows earlier LHS target", TestDryRunFormulaTargetRhsAndEarlierLhs);
            RunTest("DryRun: [P4] rejects StructureSet-only SMA; [RP] accepts & exports SMA", TestDryRunPriorityVsReportOnly);
            RunTest("DryRun: [RP] flags nonexistent structure, unmatched group shortcut, and failed formula LHS", TestDryRunReportOnlyFlagsInvalid);
            RunTest("XML: [RP] structures without constraints get default Report-Only Dmax objective", TestDefaultReportOnlyMaxDoseObjective);

            // 5. Autocomplete & Snippet Tab-Stops
            RunTest("Autocomplete: [Formula] Ri/Ax/As return full function snippets with exact tab-stops", TestAutocompleteFormulaSnippets);
            RunTest("Autocomplete: [Formula] PTV[i] bare LHS shows 3 ordered templates; hidden on RHS or with '='", TestAutocompleteIterativePtvTemplates);
            RunTest("Autocomplete: [P1]-[P4] and [RP] share Rx+SS pool, filter irrelevant paired organs, hide snippets", TestAutocompletePriorityAndRpPools);
            RunTest("SnippetSession: Tracks edits & nested structure completion, cancels on out-of-bounds edit", TestActiveSnippetSessionOffsetTracking);

            // 6. Constraint Parser & Bounds Validation
            RunTest("Constraints: Free-text D0.03cc, V20Gy, MeanDose, and MaxDose parse accurately", TestFreeTextOarConstraintParsing);
            RunTest("Constraints: ValidateEthosObjectiveBounds rejects <=0 Gy and >200 Gy", TestEthosObjectiveBoundsValidation);
            RunTest("Persistence: Load Last Input matches exact Patient+Rx SHA-256 hash without storing PHI", TestLastInputHashPersistence);

            Console.WriteLine("============================================================");
            Console.WriteLine($"Summary: {_passed} passed, {_failed} failed ({_passed + _failed} total)");
            return _failed == 0 ? 0 : 1;
        }

        private static void RunTest(string name, Action testAction)
        {
            try
            {
                testAction();
                _passed++;
                Console.WriteLine($"[PASS] {name}");
            }
            catch (Exception ex)
            {
                _failed++;
                Console.WriteLine($"[FAIL] {name}");
                Console.WriteLine($"       {ex.Message}");
            }
        }

        private static void AssertTrue(bool condition, string message)
        {
            if (!condition)
                throw new Exception("Assertion failed: " + message);
        }

        private static void AssertFalse(bool condition, string message)
        {
            if (condition)
                throw new Exception("Assertion failed (expected false): " + message);
        }

        private static void AssertEqual<T>(T expected, T actual, string message)
        {
            if (!EqualityComparer<T>.Default.Equals(expected, actual))
                throw new Exception($"Assertion failed ({message}): expected '{expected}', got '{actual}'.");
        }

        private static void AssertSequenceEqual(IEnumerable<string> expected, IEnumerable<string> actual, string message)
        {
            List<string> expList = expected.ToList();
            List<string> actList = actual.ToList();
            if (expList.Count != actList.Count || !expList.SequenceEqual(actList, StringComparer.OrdinalIgnoreCase))
            {
                throw new Exception(
                    $"Assertion failed ({message}): expected [{string.Join(", ", expList)}], got [{string.Join(", ", actList)}].");
            }
        }

        // =========================================================================
        // 1. Catalog & OAR Normalization Tests
        // =========================================================================

        private static void TestCatalogKidneyEachExpansion()
        {
            PairedOrganSpec composite;
            List<string> expanded = ExpandAndNormalizeOarNames("Kidney*(each", out composite);
            AssertTrue(composite == null, "Kidney*(each should not be a composite pair");
            AssertSequenceEqual(new[] { "Kidney_L", "Kidney_R" }, expanded, "Kidney*(each expansion");
        }

        private static void TestCatalogBothLungsExpansion()
        {
            PairedOrganSpec composite;
            List<string> expanded = ExpandAndNormalizeOarNames("Lungs (combined)", out composite);
            AssertTrue(composite != null, "Lungs (combined) should resolve a composite pair");
            AssertEqual("Lung_L", composite.LeftName, "Composite LeftName");
            AssertEqual("Lung_R", composite.RightName, "Composite RightName");
            AssertSequenceEqual(new[] { "Both_lungs" }, expanded, "Lungs (combined) expansion");
        }

        private static void TestCatalogChbtNormalization()
        {
            PairedOrganSpec composite;
            List<string> expanded = ExpandAndNormalizeOarNames("Central Hepatobiliary Tract", out composite);
            AssertSequenceEqual(new[] { "CHBT" }, expanded, "Central Hepatobiliary Tract -> CHBT");
        }

        private static void TestCatalogUniquenessGuard()
        {
            StructureRegistry reg = new StructureRegistry();
            EthosStructureEntry cord1 = reg.GetOrRegister("Cord", EthosCategory.OAR, isFormulaDerived: false, messages: null);
            EthosStructureEntry cord2 = reg.GetOrRegister("SpinalCord", EthosCategory.OAR, isFormulaDerived: false, messages: null);
            AssertEqual(cord1.XmlId, cord2.XmlId, "Cord and SpinalCord must deduplicate to same single-instance OAR");

            EthosStructureEntry cr1 = reg.GetOrRegister("SMA", EthosCategory.OAR, isFormulaDerived: false, messages: null);
            EthosStructureEntry cr2 = reg.GetOrRegister("BowelPRV", EthosCategory.ControlRegion, isFormulaDerived: true, messages: null);
            AssertEqual(EthosCategory.ControlRegion, cr1.Category, "Unknown OAR falls back to ControlRegion");
            AssertTrue(cr1.XmlId != cr2.XmlId, "Multi-instance GenericHealthyTissue ControlRegions must get distinct XmlIds");
        }

        // =========================================================================
        // 2. Notes Parser & Anatomy Validation Tests
        // =========================================================================

        private static void TestParseUserNotesWithComments()
        {
            string raw = @"
<!-- comment with [P1] FakeIgnored -->
[Anatomy] Thorax, Lung, Left
[Formula]
<!-- ignored formula line: Bad = Missing + 3 mm -->
Esophagus_PRV = Esophagus + 3 mm
[P1] Lung_L, Lung_R
[P4] Esophagus
[RP] SMA, Heart
";
            List<string> msgs = new List<string>();
            Script script = new Script();
            ParsedUserNotes notes = script.ParseUserNotes(raw, msgs);

            AssertTrue(notes.IsAnatomyValid, "Anatomy should be valid");
            AssertEqual("Thorax", notes.AnatomicalRegion, "Region");
            AssertEqual("Lung", notes.AnatomicalSite, "Site");
            AssertEqual("Left", notes.Laterality, "Laterality");
            AssertEqual(1, notes.Formulas.Count, "Commented formula must be ignored");
            AssertEqual("Esophagus_PRV", notes.Formulas[0].TargetName, "Formula LHS");
            AssertSequenceEqual(new[] { "Lung_L", "Lung_R" }, notes.PriorityRules[1], "[P1] items");
            AssertSequenceEqual(new[] { "Esophagus" }, notes.PriorityRules[4], "[P4] items");
            AssertSequenceEqual(new[] { "SMA", "Heart" }, notes.ReportOnlyRules, "[RP] items");
        }

        private static void TestDryRunMissingAnatomyFatal()
        {
            Script script = new Script();
            DryRunValidationResult res = script.RunFullInputDryRun("[Formula]\nEsophagus_PRV = Esophagus + 3 mm", null, 5, null, null);
            AssertTrue(res.FatalErrors.Count > 0, "Missing [Anatomy] must produce a fatal error");
        }

        // =========================================================================
        // 3. Formula Parser, Margin Precision & Ethos Rules Tests
        // =========================================================================

        private static void TestFormulaValidFunctions()
        {
            StructureRegistry reg = new StructureRegistry();
            reg.GetOrRegister("Bowel", EthosCategory.OAR, false, null);
            reg.GetOrRegister("PTV5000", EthosCategory.Target, false, null);

            string[] validExprs = new[]
            {
                "Bowel + 3 mm",
                "PTV5000 - 0.6 cm",
                "AsymMargin(Bowel, L=2mm, R=3mm, A=1mm, P=2mm, S=1mm, I=2mm)",
                "AxisSymMargin(PTV5000, Lat=3cm, AP=3cm, SI=2cm)",
                "Ring(PTV5000, -5mm, 8mm)"
            };

            Dictionary<string, EthosStructureEntry> aliases = new Dictionary<string, EthosStructureEntry>(StringComparer.OrdinalIgnoreCase);
            HashSet<string> skipped = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (string expr in validExprs)
            {
                string marginErr;
                AssertTrue(ValidateFormulaMarginTokens(expr, out marginErr), $"Margin tokens should pass for '{expr}': {marginErr}");
                FormulaParser parser = new FormulaParser(expr, reg, aliases, skipped, null);
                XElement node = parser.Parse();
                AssertTrue(node != null, $"Parser returned null for '{expr}'");
                string treeErr;
                AssertTrue(ValidateEthosArithmeticTree(node, out treeErr), $"Ethos tree check failed for '{expr}': {treeErr}");
            }
        }

        private static void TestFormulaInvalidMarginsAndHyphen()
        {
            string err;
            AssertFalse(ValidateFormulaMarginTokens("Bowel + 3.5 mm", out err), "3.5 mm must be rejected");
            AssertFalse(ValidateFormulaMarginTokens("Bowel + 0.35 cm", out err), "0.35 cm must be rejected");
            AssertTrue(ValidateFormulaMarginTokens("Bowel + 0.3 cm", out err), "0.3 cm (3 mm) must be accepted");

            Script script = new Script();
            AssertFalse(script.ValidateSubtractionHyphenSpacing("PTV5000 -2mm", out err), "Asymmetric subtraction spacing (left only) must be rejected");
            AssertFalse(script.ValidateSubtractionHyphenSpacing("Liver- GTVs", out err), "Asymmetric subtraction spacing (right only) must be rejected");
            AssertTrue(script.ValidateSubtractionHyphenSpacing("PTV5000 - 2 mm", out err), "Spaced subtraction must be accepted");
            AssertTrue(script.ValidateSubtractionHyphenSpacing("Liver-GTVs + 3 mm", out err), "Hyphen inside structure name must be allowed");
        }

        private static void TestFormulaInvalidRingAndZeroAsym()
        {
            StructureRegistry reg = new StructureRegistry();
            reg.GetOrRegister("Bowel", EthosCategory.OAR, false, null);
            reg.GetOrRegister("PTV5000", EthosCategory.Target, false, null);

            bool ringThrew = false;
            try
            {
                new FormulaParser("Ring(PTV5000, 8mm, 5mm)", reg, null, null, null).Parse();
            }
            catch (Exception)
            {
                ringThrew = true;
            }
            AssertTrue(ringThrew, "Ring with inner >= outer must throw");

            bool asymThrew = false;
            try
            {
                new FormulaParser("AsymMargin(Bowel, L=0mm, R=2mm, A=2mm, P=2mm, S=2mm, I=2mm)", reg, null, null, null).Parse();
            }
            catch (Exception)
            {
                asymThrew = true;
            }
            AssertTrue(asymThrew, "AsymMargin with 0mm must throw (strictly positive required)");
        }

        // =========================================================================
        // 4. Dry-Run Validation Tests ([Formula], [P1]-[P4], [RP])
        // =========================================================================

        private static RxValidationContext CreateSampleThoraxContext()
        {
            RxValidationContext ctx = new RxValidationContext();
            ctx.RxCanonicalKeys.Add("esophagus");
            ctx.RxCanonicalKeys.Add("heart");
            ctx.RxCanonicalKeys.Add("gtv3000esophln");
            ctx.RxCanonicalKeys.Add("ptv3500esophln");
            ctx.RxTargetExactNames.Add("GTV3000_EsophLN");
            ctx.RxTargetExactNames.Add("PTV3500_EsophLN");
            ctx.RxTargetNames.Add("GTV3000_EsophLN");
            ctx.RxTargetNames.Add("PTV3500_EsophLN");

            ctx.StructureSetExactIds.Add("SMA");
            ctx.StructureSetCanonicalKeys.Add("sma");
            ctx.StructureSetExactIds.Add("Lung_L");
            ctx.StructureSetCanonicalKeys.Add("lungl");
            ctx.StructureSetExactIds.Add("GTV3000_EsophLN");
            ctx.StructureSetTargetIds.Add("GTV3000_EsophLN");
            return ctx;
        }

        private static void TestDryRunFormulaUnknownNonTargetRhs()
        {
            Script script = new Script();
            RxValidationContext ctx = CreateSampleThoraxContext();
            string notes = @"
[Anatomy] Thorax, Lung, Left
[Formula]
Esophagus_PRV = Esophagus + 3 mm
SMA_PRV = SMA + 3 mm
test = test_input + 3 cm
Ring2cm = Ring(Structure, -5mm, 8mm)
";
            DryRunValidationResult res = script.RunFullInputDryRun(notes, null, 5, null, ctx);
            AssertEqual(0, res.FatalErrors.Count, "No fatal errors expected");
            AssertEqual(2, res.FilteredNotes.Formulas.Count, "Esophagus_PRV and SMA_PRV should survive");
            AssertEqual(2, res.SkippableWarnings.Count, "test_input and Structure should be flagged");
            AssertTrue(res.SkippableWarnings.Any(w => w.Contains("test_input")), "Warning must mention test_input");
            AssertTrue(res.SkippableWarnings.Any(w => w.Contains("[Structure]")), "Warning must mention Structure");
        }

        private static void TestDryRunFormulaTargetRhsAndEarlierLhs()
        {
            Script script = new Script();
            RxValidationContext ctx = CreateSampleThoraxContext();
            string notes = @"
[Anatomy] Thorax, Lung, Left
[Formula]
PTV3000_EsophLN = GTV3000_EsophLN + 3 mm
PTV3500_EsophLN = PTV3000_EsophLN - 0.6 cm
PTV_bad = GTV_Missing + 3 mm
";
            DryRunValidationResult res = script.RunFullInputDryRun(notes, null, 5, null, ctx);
            AssertEqual(2, res.FilteredNotes.Formulas.Count, "Both valid PTV formulas (including chained LHS) should pass");
            AssertEqual(1, res.SkippableWarnings.Count, "Missing GTV_Missing should be flagged");
            AssertTrue(res.SkippableWarnings[0].Contains("GTV_Missing"), "Warning must mention GTV_Missing");
        }

        private static void TestDryRunPriorityVsReportOnly()
        {
            Script script = new Script();
            RxValidationContext ctx = CreateSampleThoraxContext();
            string notes = @"
[Anatomy] Thorax, Lung, Left
[Formula]
Esophagus_PRV = Esophagus + 3 mm
[P4] SMA, Esophagus
[RP] SMA, Heart, Esophagus_PRV, Lung_each
";
            DryRunValidationResult res = script.RunFullInputDryRun(notes, null, 5, null, ctx);
            AssertEqual(1, res.SkippableWarnings.Count, "Only [P4] SMA should warn");
            AssertTrue(res.SkippableWarnings[0].Contains("[P4] 'SMA'"), "[P4] SMA warning expected");
            AssertSequenceEqual(new[] { "Esophagus" }, res.FilteredNotes.PriorityRules[4], "Filtered [P4]");
            AssertSequenceEqual(new[] { "SMA", "Heart", "Esophagus_PRV", "Lung_each" }, res.FilteredNotes.ReportOnlyRules, "Filtered [RP]");

            // Verify RegisterPriorityOnlyStructures registers SMA in XML registry
            StructureRegistry reg = new StructureRegistry();
            script.RegisterPriorityOnlyStructures(
                res.FilteredNotes,
                reg,
                new HashSet<string>(StringComparer.OrdinalIgnoreCase),
                new List<string>());

            EthosStructureEntry smaEntry = reg.FindByName("SMA");
            AssertTrue(smaEntry != null, "SMA in [RP] must be registered for XML export");
            AssertEqual(EthosCategory.ControlRegion, smaEntry.Category, "SMA exports as ControlRegion");
        }

        private static void TestDryRunReportOnlyFlagsInvalid()
        {
            Script script = new Script();
            RxValidationContext ctx = CreateSampleThoraxContext();
            string notes = @"
[Anatomy] Thorax, Lung, Left
[Formula]
test = test_input + 3 cm
[RP] SMA, FakeOrgan, Kidney_each, test
";
            DryRunValidationResult res = script.RunFullInputDryRun(notes, null, 5, null, ctx);
            AssertSequenceEqual(new[] { "SMA" }, res.FilteredNotes.ReportOnlyRules, "Only valid SMA survives in [RP]");
            AssertTrue(res.SkippableWarnings.Any(w => w.Contains("[RP] 'FakeOrgan'")), "FakeOrgan must be flagged");
            AssertTrue(res.SkippableWarnings.Any(w => w.Contains("[RP] 'Kidney_each'")), "Unmatched Kidney_each must be flagged");
            AssertTrue(res.SkippableWarnings.Any(w => w.Contains("[RP] 'test'")), "Failed formula LHS 'test' must be flagged in [RP]");
        }

        private static void TestDefaultReportOnlyMaxDoseObjective()
        {
            Script script = new Script();
            StructureRegistry reg = new StructureRegistry();
            EthosStructureEntry heart = reg.GetOrRegister("Heart", EthosCategory.OAR, false, null);

            ParsedUserNotes notes = new ParsedUserNotes();
            notes.ReportOnlyRules.Add("TEST_RP");
            notes.ReportOnlyRules.Add("Heart");
            notes.ReportOnlyRules.Add("Kidney_each");

            script.RegisterPriorityOnlyStructures(
                notes,
                reg,
                new HashSet<string>(StringComparer.OrdinalIgnoreCase),
                new List<string>());

            EthosStructureEntry testRp = reg.FindByName("TEST_RP");
            EthosStructureEntry kidneyL = reg.FindByName("Kidney_L");
            EthosStructureEntry kidneyR = reg.FindByName("Kidney_R");
            AssertTrue(testRp != null && kidneyL != null && kidneyR != null, "All [RP] structures should be registered");

            // Heart already has an Rx constraint in PhaseOARObjectives; TEST_RP and Kidney_L/R have none
            XElement phaseOarObjectivesEl = new XElement("PhaseOARObjectives",
                new XElement("Objective",
                    new XElement("StructureId", heart.XmlId),
                    new XElement("ClinicalGoal",
                        new XElement("Type", "DoseVolume"),
                        new XElement("Qualifier", "ShouldBeLessOrEqual"),
                        new XElement("Volume", new XElement("Value", "0.03"), new XElement("Unit", "Absolute")),
                        new XElement("Dose", new XElement("Value", "38"), new XElement("Unit", "Absolute")))));

            script.AddDefaultReportOnlyMaxDoseObjectives(notes, reg, phaseOarObjectivesEl);

            List<XElement> objs = phaseOarObjectivesEl.Elements("Objective").ToList();
            AssertEqual(4, objs.Count, "Heart (existing) + TEST_RP + Kidney_L + Kidney_R");

            // Heart must still have only its original objective (no extra MaximumDose added)
            AssertEqual(1, objs.Count(o => (string)o.Element("StructureId") == heart.XmlId), "Heart should not get duplicate objective");

            // Verify exact Report-Only MaximumDose XML structure on TEST_RP
            XElement rpObj = objs.FirstOrDefault(o => (string)o.Element("StructureId") == testRp.XmlId);
            AssertTrue(rpObj != null, "TEST_RP must get a default MaximumDose objective");
            AssertTrue(rpObj.Element("Priority") == null, "Report-Only objective must have no Priority");
            XElement goal = rpObj.Element("ClinicalGoal");
            AssertEqual("MaximumDose", (string)goal.Element("Type"), "ClinicalGoal Type");
            AssertTrue(goal.Element("Qualifier") == null, "Report-Only Dmax must have no Qualifier");
            AssertTrue(goal.Element("Dose") == null, "Report-Only Dmax must have no Dose");
            AssertEqual("0", (string)goal.Element("Volume").Element("Value"), "Volume Value");
            AssertEqual("Absolute", (string)goal.Element("Volume").Element("Unit"), "Volume Unit");

            // Both Kidney_L and Kidney_R must also receive default MaximumDose objectives
            AssertTrue(objs.Any(o => (string)o.Element("StructureId") == kidneyL.XmlId && (string)o.Element("ClinicalGoal").Element("Type") == "MaximumDose"), "Kidney_L default Dmax");
            AssertTrue(objs.Any(o => (string)o.Element("StructureId") == kidneyR.XmlId && (string)o.Element("ClinicalGoal").Element("Type") == "MaximumDose"), "Kidney_R default Dmax");
        }

        // =========================================================================
        // 5. Autocomplete & Snippet Tab-Stop Tests
        // =========================================================================

        private static void TestAutocompleteFormulaSnippets()
        {
            List<string> baseStructs = new List<string> { "Bowel", "PTV5000" };

            AutocompleteQuery qRing = BuildAutocompleteQuery("[Formula]\nRing2cm = Ri", 22, baseStructs, false);
            AssertSequenceEqual(new[] { "Ring(Structure, inner_mm, outer_mm)" }, qRing.Candidates.Select(c => c.DisplayText), "Ri match");
            AssertSequenceEqual(
                new[] { "Structure", "inner_mm", "outer_mm" },
                qRing.Candidates[0].TabStops.Select(ts => qRing.Candidates[0].InsertText.Substring(ts.RelativeStart, ts.Length)),
                "Ring tab-stops");

            AutocompleteQuery qAxis = BuildAutocompleteQuery("[Formula]\nM1 = Ax", 17, baseStructs, false);
            AssertSequenceEqual(new[] { "AxisSymMargin(Structure, Lat=0mm, AP=0mm, SI=0mm)" }, qAxis.Candidates.Select(c => c.DisplayText), "Ax match");
            AssertSequenceEqual(
                new[] { "Structure", "0mm", "0mm", "0mm" },
                qAxis.Candidates[0].TabStops.Select(ts => qAxis.Candidates[0].InsertText.Substring(ts.RelativeStart, ts.Length)),
                "AxisSymMargin tab-stops");

            AutocompleteQuery qAsym = BuildAutocompleteQuery("[Formula]\nM2 = As", 17, baseStructs, false);
            AssertSequenceEqual(new[] { "AsymMargin(Structure, L=0mm, R=0mm, A=0mm, P=0mm, S=0mm, I=0mm)" }, qAsym.Candidates.Select(c => c.DisplayText), "As match");
            AssertSequenceEqual(
                new[] { "Structure", "0mm", "0mm", "0mm", "0mm", "0mm", "0mm" },
                qAsym.Candidates[0].TabStops.Select(ts => qAsym.Candidates[0].InsertText.Substring(ts.RelativeStart, ts.Length)),
                "AsymMargin tab-stops");
        }

        private static void TestAutocompleteIterativePtvTemplates()
        {
            List<string> baseStructs = new List<string> { "GTV5000", "PTV5000" };

            string bareLhs = "[Formula]\nPTV[i]";
            AutocompleteQuery qLhs = BuildAutocompleteQuery(bareLhs, bareLhs.Length, baseStructs, false);
            AssertSequenceEqual(
                new[] { "PTV[i] = GTV[i] + 0 mm", "PTV[i] = CTV[i] + 0 mm", "PTV[i] = ITV[i] + 0 mm" },
                qLhs.Candidates.Select(c => c.DisplayText),
                "Bare LHS PTV[i] must show 3 templates in GTV -> CTV -> ITV order");
            AssertEqual("0", qLhs.Candidates[0].InsertText.Substring(qLhs.Candidates[0].TabStops[0].RelativeStart, qLhs.Candidates[0].TabStops[0].Length), "Tab-stop selects '0'");

            // When '=' already exists on the line, full assignment templates must NOT appear
            string lhsWithEq = "[Formula]\nPTV[i] = GTV[i] + 3 mm";
            AutocompleteQuery qWithEq = BuildAutocompleteQuery(lhsWithEq, 16, baseStructs, false);
            AssertEqual(0, qWithEq.Candidates.Count, "No duplicate '=' template when '=' already on line");

            // On RHS, full assignment templates must NOT appear
            string rhs = "[Formula]\nCustom = PTV[i]";
            AutocompleteQuery qRhs = BuildAutocompleteQuery(rhs, rhs.Length, baseStructs, false);
            AssertEqual(0, qRhs.Candidates.Count, "No full assignment template on RHS");
        }

        private static void TestAutocompletePriorityAndRpPools()
        {
            List<string> baseStructs = new List<string> { "Aorta", "Cord", "Esophagus", "GTV3000_EsophLN", "Lung_L", "Lung_R", "PTV3500_EsophLN", "SMA" };
            string note = "[Anatomy] Thorax, Lung, Left\n[Formula]\nEsophagus_PRV = Esophagus + 3 mm\n";

            AutocompleteQuery qP1 = BuildAutocompleteQuery(note + "[P1] ", (note + "[P1] ").Length, baseStructs, true);
            AutocompleteQuery qRp = BuildAutocompleteQuery(note + "[RP] ", (note + "[RP] ").Length, baseStructs, true);
            AutocompleteQuery qFormula = BuildAutocompleteQuery(note, note.Length, baseStructs, true);

            List<string> p1Names = qP1.Candidates.Select(c => c.DisplayText).ToList();
            List<string> rpNames = qRp.Candidates.Select(c => c.DisplayText).ToList();
            List<string> formulaNames = qFormula.Candidates.Select(c => c.DisplayText).ToList();

            AssertSequenceEqual(p1Names, rpNames, "[P1] and [RP] must share the exact same autocomplete list");
            AssertTrue(p1Names.Contains("SMA"), "[P1]/[RP] share Rx+StructureSet base structures");
            AssertTrue(p1Names.Contains("Esophagus_PRV"), "[P1]/[RP] include [Formula] LHS");
            AssertTrue(p1Names.Contains("Lung_each"), "[P1]/[RP] include applicable Lung_each shortcut");
            AssertFalse(p1Names.Contains("Kidney_each"), "Irrelevant Kidney_each must be filtered out");
            AssertFalse(p1Names.Contains("Cochleas"), "Irrelevant Cochleas must be filtered out");
            AssertFalse(p1Names.Contains("CTVs"), "Irrelevant CTVs must be filtered out");
            AssertFalse(p1Names.Any(n => n.StartsWith("Ring(") || n.StartsWith("PTV[i] =")), "[P1]/[RP] must not include formula snippets");
            AssertTrue(formulaNames.Contains("Ring(Structure, inner_mm, outer_mm)"), "[Formula] includes Ring snippet");
            AssertTrue(formulaNames.Contains("PTV[i] = GTV[i] + 0 mm"), "[Formula] includes PTV[i] template on bare LHS");
        }

        private static void TestActiveSnippetSessionOffsetTracking()
        {
            AutocompleteCandidate ringCand = CreateSnippetCandidate("Ring(${Structure}, ${inner_mm}, ${outer_mm})");
            ActiveSnippetSession sess = ActiveSnippetSession.Create(10, ringCand);

            // Replace "Structure" (at 15, len 9) -> "P" (len 1) -> accepted autocomplete "PTV5000" (len 7)
            AssertTrue(sess.ApplyEdit(15, 9, 1), "Typing 'P' inside field 0");
            AssertTrue(sess.ApplyEdit(15, 1, 7), "Accepting 'PTV5000' inside field 0");
            AssertEqual(7, sess.Fields[0].Length, "Field 0 length after PTV5000");

            // Replace "inner_mm" -> "-5mm"
            AssertTrue(sess.ApplyEdit(sess.Fields[1].Start, sess.Fields[1].Length, 4), "Replacing inner_mm with -5mm");
            // Replace "outer_mm" -> "8mm"
            AssertTrue(sess.ApplyEdit(sess.Fields[2].Start, sess.Fields[2].Length, 3), "Replacing outer_mm with 8mm");
            AssertEqual(10 + "Ring(PTV5000, -5mm, 8mm)".Length, sess.RangeEnd, "Final RangeEnd matches final text length");

            // Editing outside snippet bounds must cancel session
            AssertFalse(sess.ApplyEdit(2, 1, 1), "Out-of-bounds edit must return false");
        }

        // =========================================================================
        // 6. Constraint Parser & Bounds Validation Tests
        // =========================================================================

        private static void TestFreeTextOarConstraintParsing()
        {
            Script script = new Script();
            List<string> msgs = new List<string>();
            List<double> doses = new List<double> { 35.0 };

            ParsedConstraint dv = script.ParseFreeTextOarConstraint("D0.03cc", "", "33", "Gy", "PBT", null, doses, null, msgs);
            AssertTrue(dv != null, "D0.03cc < 33Gy should parse");
            AssertEqual("DoseVolume", dv.EthosType, "DoseVolume type");
            AssertEqual(0.03, dv.VolumeValue, "Volume 0.03cc");
            AssertEqual(33.0, dv.DoseValue, "Dose 33 Gy");

            ParsedConstraint vd = script.ParseFreeTextOarConstraint("V20Gy", "", "5", "%", "Lung_L", null, doses, null, msgs);
            AssertTrue(vd != null, "V20Gy < 5% should parse");
            AssertEqual("VolumeDose", vd.EthosType, "VolumeDose type");
            AssertEqual(20.0, vd.DoseValue, "Dose 20 Gy");
            AssertEqual(5.0, vd.VolumeValue, "Volume 5%");

            ParsedConstraint mean = script.ParseFreeTextOarConstraint("Mean", "", "6", "Gy", "Lung_L", null, doses, null, msgs);
            AssertTrue(mean != null, "Mean < 6Gy should parse");
            AssertEqual("MeanDose", mean.EthosType, "MeanDose type");
            AssertEqual(6.0, mean.DoseValue, "Mean 6 Gy");

            ParsedConstraint dmax = script.ParseFreeTextOarConstraint("Max", "", "35", "Gy", "Esophagus", null, doses, null, msgs);
            AssertTrue(dmax != null, "Max < 35Gy should parse");
            AssertEqual("MaximumDose", dmax.EthosType, "MaximumDose type");
            AssertEqual(35.0, dmax.DoseValue, "Max 35 Gy");
        }

        private static void TestEthosObjectiveBoundsValidation()
        {
            List<string> msgs = new List<string>();

            ParsedConstraint zeroDose = new ParsedConstraint
            {
                EthosType = "MaximumDose",
                HasDose = true,
                DoseValue = 0.0,
                DoseUnit = "Absolute"
            };
            AssertFalse(ValidateEthosObjectiveBounds("Heart", zeroDose, msgs), "0 Gy objective must be rejected");

            ParsedConstraint hugeDose = new ParsedConstraint
            {
                EthosType = "MaximumDose",
                HasDose = true,
                DoseValue = 3600.0,
                DoseUnit = "Absolute"
            };
            AssertFalse(ValidateEthosObjectiveBounds("Heart", hugeDose, msgs), "3600 Gy typo must be rejected");

            ParsedConstraint validDose = new ParsedConstraint
            {
                EthosType = "MaximumDose",
                HasDose = true,
                DoseValue = 35.0,
                DoseUnit = "Absolute"
            };
            AssertTrue(ValidateEthosObjectiveBounds("Heart", validDose, msgs), "35 Gy objective must pass");
        }

        private static void TestLastInputHashPersistence()
        {
            string tempFile = System.IO.Path.Combine(
                System.IO.Path.GetTempPath(),
                "Rx2EthosAdapt_Test_" + Guid.NewGuid().ToString("N") + ".txt");

            try
            {
                string hashPt1Rx1 = ComputePatientRxHash("MRN_12345", "Rx_Lung_SBRT");
                string hashPt1Rx2 = ComputePatientRxHash("MRN_12345", "Rx_Liver_SBRT");
                string hashPt2Rx1 = ComputePatientRxHash("MRN_99999", "Rx_Lung_SBRT");

                // First run (file does not exist yet) returns null
                AssertTrue(TryLoadLastInputForKey(hashPt1Rx1, tempFile) == null, "Missing file must return null");

                string sampleText = "[Anatomy] Thorax, Lung, Left\n[Formula]\nEsophagus_PRV = Esophagus + 3 mm\n[RP] SMA";
                TrySaveLastInputForKey(hashPt1Rx1, sampleText, tempFile);

                // Same patient & same Rx loads exact saved text
                AssertEqual(sampleText, TryLoadLastInputForKey(hashPt1Rx1, tempFile), "Same Patient+Rx must restore exact text");

                // Different Rx or different patient must NOT load saved text
                AssertTrue(TryLoadLastInputForKey(hashPt1Rx2, tempFile) == null, "Different Rx must return null");
                AssertTrue(TryLoadLastInputForKey(hashPt2Rx1, tempFile) == null, "Different Patient must return null");

                // Stored file must not contain plaintext MRN or Rx ID
                string diskContent = System.IO.File.ReadAllText(tempFile);
                AssertFalse(diskContent.Contains("MRN_12345"), "Saved file must not contain plaintext MRN");
                AssertFalse(diskContent.Contains("Rx_Lung_SBRT"), "Saved file must not contain plaintext Rx ID");
            }
            finally
            {
                if (System.IO.File.Exists(tempFile))
                    System.IO.File.Delete(tempFile);
            }
        }
    }
}
