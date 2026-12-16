using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Xml;
using System.Xml.Linq;
using Microsoft.Win32;
using VMS.TPS.Common.Model.API;
using VMS.TPS.Common.Model.Types;

// ==============================================================================
// <copyright file="Rx2EthosAdaptive.cs" company="">
//     Copyright (c) 2026 Xueyan Lu. All rights reserved.
// </copyright>
// <author>Xueyan Lu</author>
// <description>
//     Exports ARIA Draft Adaptive Prescriptions to Ethos Adaptive Template XML files
//     (<TreatmentInstruction>, SchemaVersion 2.0).
//     Modular architecture (partial class Script compiled into one single DLL):
//       1. Rx2EthosAdaptive.cs             - Entry point, Pre-check, WPF UI, Notes parser, XML builder, Priorities
//       2. Rx2EthosAdaptive.Catalog.cs     - Complete verified Ethos OAR/ControlRegion catalog, uniqueness, colors, paired organs
//       3. Rx2EthosAdaptive.Constraints.cs - Target/OAR/FreeText/MVS constraint parsers & read-only Liver-GTVs volume math
//       4. Rx2EthosAdaptive.Formula.cs     - Recursive-descent formula parser, Ethos 4-case validator & iterative/auto formulas
// </description>
// <history>
//     v1.0.0.1 - 2026-11-20 - Initial Release.
//     v1.0.0.2 - 2026-12-15 - Added verified OAR codes/Rt-Lt aliases, CHBT auto-formula, notices, and live editor autocomplete.
// </history>
// <disclaimer>
//     DISCLAIMER — FOR RESEARCH / EDUCATIONAL USE ONLY; NOT A MEDICAL DEVICE.
//     This Eclipse Scripting API (ESAPI) script is provided "AS IS", without warranty
//     of any kind, express or implied, including but not limited to warranties of
//     merchantability, fitness for a particular purpose, or clinical accuracy.
//     This software is NOT cleared or approved by the FDA or any regulatory authority
//     for clinical use and is NOT affiliated with or endorsed by Varian Medical Systems.
//
//     Any individual or institution using this script assumes SOLE AND FULL
//     RESPONSIBILITY for commissioning, testing, validating, and independently
//     verifying all generated outputs (including exported XML templates, anatomy
//     selections, structure names/codes, derivation formulas, doses, fractions,
//     constraints, and priorities) prior to any clinical use, and assumes SOLE
//     AND FULL RESPONSIBILITY for all clinical results.
//
//     In no event shall the author or copyright holder be liable for any clinical
//     error, treatment planning error, patient injury, or any direct, indirect,
//     incidental, special, or consequential damages arising out of or in connection
//     with the use or misuse of this script.
// </disclaimer>
// ==============================================================================
[assembly: AssemblyTitle("Rx2EthosAdaptive")]
[assembly: AssemblyDescription("Exports Aria Draft Prescriptions to Ethos Adaptive Template xml files")]
[assembly: AssemblyConfiguration("")]
[assembly: AssemblyCompany("")]
[assembly: AssemblyProduct("Ethos Adaptive Template xml files")]
[assembly: AssemblyCopyright("Copyright © 2026 Xueyan Lu (MIT License)")]
[assembly: AssemblyTrademark("")]
[assembly: AssemblyCulture("")]
[assembly: AssemblyVersion("1.0.0.2")]
[assembly: AssemblyFileVersion("1.0.0.2")]
[assembly: AssemblyInformationalVersion("1.0.0.2")]

[assembly: ESAPIScript(IsWriteable = false)]

namespace VMS.TPS
{
    public partial class Script
    {
        // Ethos TreatmentInstruction rejects invalid goal doses (<= 0 or unrealistically high Gy such as 3600 Gy typo).
        private const double MaxEthosAbsoluteDoseGy = 200.0;

        // Fixed Ethos Phase & ContourRing defaults (not exposed in WPF UI; adjust in Ethos after import if needed).
        private const bool FixedIsAdaptive = true;
        private const bool FixedIsStereotactic = true;
        private const bool FixedUseP1OarNormalization = false;
        private const bool FixedAutoGenerateContourRing = true;

        #region Entry Point

        public void Execute(ScriptContext context)
        {
            if (context.Patient == null)
            {
                MessageBox.Show("Please open a patient first.", "Rx2EthosAdaptive", MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }

            // 1. Traverse Courses -> TreatmentPhases -> Prescriptions (Status == 'Draft' ONLY, any Technique)
            List<DraftRxCandidate> draftPrescriptions = GetDraftPrescriptions(context.Patient);
            if (draftPrescriptions.Count == 0)
            {
                MessageBox.Show(
                    "No prescriptions with Status 'Draft' were found.",
                    "Rx2EthosAdaptive",
                    MessageBoxButton.OK,
                    MessageBoxImage.Information);
                return;
            }

            // If more than one Draft Rx exists, prompt user to pick ONE Rx to export (one XML per Rx).
            // If only one Draft Rx exists, proceed directly without prompting.
            DraftRxCandidate selectedCandidate = draftPrescriptions.Count == 1
                ? draftPrescriptions[0]
                : ShowRxPickerDialog(draftPrescriptions);

            if (selectedCandidate == null)
            {
                return;
            }

            int exportedCount = 0;
            List<string> allMessages = new List<string>();
            List<string> savedFiles = new List<string>();
            string lastSubmittedRawNotes = null;

            foreach (RTPrescription rx in new[] { selectedCandidate.Prescription })
            {
                string rxName = !string.IsNullOrWhiteSpace(rx.Name) ? rx.Name.Trim() : rx.Id.Trim();
                int rxFractions = GetPrescriptionFractions(rx);

                // Fatal check: Ethos XML cannot be imported without valid PrescribedSessions
                if (rxFractions <= 0)
                {
                    MessageBox.Show(
                        $"Rx '{rxName}' does not have a valid Number of Fractions.\n" +
                        "Cannot generate a valid Ethos XML without PrescribedSessions.\n\nPlease fix the Rx in ARIA first.",
                        "Missing Fractions in Rx",
                        MessageBoxButton.OK,
                        MessageBoxImage.Error);
                    return;
                }

                // 2. Run Rx Pre-Check (displayed as a collapsible top banner inside the main window)
                List<string> preCheckIssues = RunRxPreCheck(rx, rxFractions, context.StructureSet);
                string rxReferenceText = BuildRxReferenceSummary(rx, rxName, rxFractions);
                RxValidationContext rxValidationContext = BuildRxValidationContext(rx, rxFractions, context.StructureSet);
                List<string> autocompleteBaseStructures = BuildAutocompleteBaseStructures(rx, context.StructureSet);
                string patientRxHash = ComputePatientRxHash(context.Patient.Id, rx.Id);
                string savedLastInput = TryLoadLastInputForKey(patientRxHash);

                // 3. Unified WPF Window: Top Pre-Check Expander + Rx Reference + GridSplitter + Editor + Inline Dry-Run Validation
                InputDialogResult dialogOutcome = ShowInputDialog(
                    rxName,
                    rxReferenceText,
                    preCheckIssues,
                    autocompleteBaseStructures,
                    savedLastInput,
                    rawText => RunFullInputDryRun(rawText, rx, rxFractions, context.StructureSet, rxValidationContext));

                if (dialogOutcome == null || dialogOutcome.FilteredNotes == null)
                {
                    continue;
                }

                lastSubmittedRawNotes = dialogOutcome.RawNotesText;
                TrySaveLastInputForKey(patientRxHash, dialogOutcome.RawNotesText);

                List<string> rxMessages = new List<string>();
                if (dialogOutcome.SkippableWarnings != null)
                {
                    foreach (string sw in dialogOutcome.SkippableWarnings)
                    {
                        if (!string.IsNullOrWhiteSpace(sw) && !rxMessages.Contains(sw))
                            rxMessages.Add(sw);
                    }
                }

                // 4. Build Ethos TreatmentInstruction XML using validated/filtered notes
                string ethosDisplayName;
                XDocument xmlDoc = BuildEthosXml(
                    context.Patient,
                    rx,
                    rxFractions,
                    dialogOutcome.FilteredNotes,
                    context.StructureSet,
                    FixedIsAdaptive,
                    FixedIsStereotactic,
                    FixedUseP1OarNormalization,
                    FixedAutoGenerateContourRing,
                    rxMessages,
                    out ethosDisplayName);

                // 5. Prompt SaveFileDialog to save this Rx's XML
                string safeRxFileName = SanitizeFileName($"{ethosDisplayName}.xml");
                SaveFileDialog saveDialog = new SaveFileDialog
                {
                    Title = $"Save Ethos Adaptive Template XML - {ethosDisplayName}",
                    Filter = "Ethos Template XML (*.xml)|*.xml|All Files (*.*)|*.*",
                    FileName = safeRxFileName,
                    DefaultExt = ".xml",
                    InitialDirectory = Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments)
                };

                if (saveDialog.ShowDialog() == true)
                {
                    XmlWriterSettings xmlSettings = new XmlWriterSettings
                    {
                        Encoding = new UTF8Encoding(false),
                        Indent = true,
                        IndentChars = "  ",
                        NewLineChars = "\r\n",
                        NewLineHandling = NewLineHandling.Replace
                    };

                    using (XmlWriter writer = XmlWriter.Create(saveDialog.FileName, xmlSettings))
                    {
                        xmlDoc.Save(writer);
                    }

                    exportedCount++;
                    savedFiles.Add(saveDialog.FileName);
                }

                foreach (string msg in rxMessages)
                {
                    if (string.IsNullOrWhiteSpace(msg) || msg.StartsWith("[Info]", StringComparison.OrdinalIgnoreCase))
                        continue;
                    if (!allMessages.Contains(msg))
                        allMessages.Add(msg);
                }
            }

            // 6. Copyable scrollable Export Summary window
            ShowExportSummaryDialog(exportedCount, savedFiles, allMessages, lastSubmittedRawNotes);
        }

        #endregion

        #region 1. ESAPI Draft Adaptive Prescription Discovery & Pre-Check

        private class DraftRxCandidate
        {
            public RTPrescription Prescription;
            public string CourseId;
            public string DisplayLabel;
        }

        private List<DraftRxCandidate> GetDraftPrescriptions(Patient patient)
        {
            List<DraftRxCandidate> matching = new List<DraftRxCandidate>();
            if (patient.Courses == null)
                return matching;

            foreach (Course course in patient.Courses)
            {
                if (course.TreatmentPhases == null)
                    continue;

                foreach (var phase in course.TreatmentPhases)
                {
                    if (phase.Prescriptions == null)
                        continue;

                    foreach (RTPrescription rx in phase.Prescriptions)
                    {
                        string status = rx.Status != null ? rx.Status.ToString().Trim() : string.Empty;
                        if (!status.Equals("Draft", StringComparison.OrdinalIgnoreCase))
                            continue;

                        string rxName = !string.IsNullOrWhiteSpace(rx.Name) ? rx.Name.Trim() : rx.Id.Trim();
                        string tech = !string.IsNullOrWhiteSpace(rx.Technique) ? rx.Technique.Trim() : "N/A";
                        string site = !string.IsNullOrWhiteSpace(rx.Site) ? rx.Site.Trim() : "N/A";
                        int fx = GetPrescriptionFractions(rx);
                        string fxStr = fx > 0 ? $"{fx} Fx" : "No Fx";

                        List<string> targetList = new List<string>();
                        if (rx.Targets != null)
                        {
                            foreach (RTPrescriptionTarget t in rx.Targets)
                            {
                                string tn = NormalizeStructureName(t.TargetId);
                                if (!string.IsNullOrWhiteSpace(tn) && !targetList.Any(x => x.Equals(tn, StringComparison.OrdinalIgnoreCase)))
                                    targetList.Add(tn);
                            }
                        }
                        string targetsText = targetList.Count > 0 ? string.Join(", ", targetList) : "(No Targets)";

                        matching.Add(new DraftRxCandidate
                        {
                            Prescription = rx,
                            CourseId = course.Id ?? string.Empty,
                            DisplayLabel = $"{rxName}  |  Course: {course.Id}  |  Site: {site}  |  Tech: {tech}  |  {fxStr}  |  Targets: {targetsText}"
                        });
                    }
                }
            }

            return matching;
        }

        private int GetPrescriptionFractions(RTPrescription rx)
        {
            if (rx.NumberOfFractions.HasValue && rx.NumberOfFractions.Value > 0)
                return rx.NumberOfFractions.Value;

            if (rx.Targets != null)
            {
                foreach (RTPrescriptionTarget t in rx.Targets)
                {
                    if (t.NumberOfFractions > 0)
                        return t.NumberOfFractions;
                }
            }

            return 0;
        }

        // Pre-check scans Rx BEFORE user fills WPF [Anatomy]/[P1]-[RP]/[Formula].
        // Triggers ONLY on genuine errors / missing non-formula structures:
        //   1. Missing Fractions
        //   2. Targets missing Dose/Fractions (incl. TargetConstraintsWithoutTargetLevel)
        //   3. Duplicate single-instance OARs/ControlRegions (all codes except HealthyTissue, Pacemaker, Unidentified structure, Markers)
        //   4. Unparseable / missing-unit / out-of-bounds Target & OAR constraints
        //   5. Multi-dose-level relative '%' OAR D constraints
        //   6. Unconvertible MVS constraints
        //   7. Rx structures missing/empty in active StructureSet (excluding formula-derivable structures)
        private List<string> RunRxPreCheck(RTPrescription rx, int rxFractions, StructureSet activeStructureSet)
        {
            List<string> issues = new List<string>();
            Action<string> addIssue = msg =>
            {
                if (!string.IsNullOrWhiteSpace(msg) &&
                    !msg.StartsWith("[Info]", StringComparison.OrdinalIgnoreCase) &&
                    !issues.Contains(msg))
                {
                    issues.Add(msg);
                }
            };

            if (rxFractions <= 0)
            {
                addIssue("[Prescription] -> Missing valid Number of Fractions (cannot generate PrescribedSessions).");
            }

            Dictionary<string, double> validTargetTotalDoseGy = new Dictionary<string, double>(StringComparer.OrdinalIgnoreCase);
            HashSet<string> skippedTargetKeys = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            List<string> validRxTargetNames = new List<string>();
            List<string> rxNonPtvTargetNames = new List<string>();

            if (rx.Targets != null)
            {
                foreach (RTPrescriptionTarget t in rx.Targets)
                {
                    string name = NormalizeStructureName(t.TargetId);
                    if (string.IsNullOrWhiteSpace(name))
                        continue;

                    double fxGy = DoseValueToGy(t.DosePerFraction);
                    int tFx = t.NumberOfFractions > 0 ? t.NumberOfFractions : rxFractions;
                    bool hasValidDoseAndFx = !double.IsNaN(fxGy) && fxGy > 0 && tFx > 0;

                    List<RTPrescriptionConstraint> cList = t.Constraints != null
                        ? t.Constraints.ToList()
                        : new List<RTPrescriptionConstraint>();
                    bool hasConstraints = HasAnyPopulatedConstraint(cList);

                    if (!hasValidDoseAndFx)
                    {
                        if (hasConstraints || name.StartsWith("PTV", StringComparison.OrdinalIgnoreCase))
                        {
                            skippedTargetKeys.Add(CanonicalAliasKey(name));
                            addIssue($"[{name}] -> Missing prescribed Dose or Fractions in Rx.");
                            continue;
                        }
                        else
                        {
                            if (!validRxTargetNames.Any(x => x.Equals(name, StringComparison.OrdinalIgnoreCase)))
                                validRxTargetNames.Add(name);
                            if (!name.StartsWith("PTV", StringComparison.OrdinalIgnoreCase) &&
                                !rxNonPtvTargetNames.Any(x => x.Equals(name, StringComparison.OrdinalIgnoreCase)))
                                rxNonPtvTargetNames.Add(name);
                            continue;
                        }
                    }

                    validTargetTotalDoseGy[name] = Truncate2Decimals(fxGy * tFx);
                    if (!validRxTargetNames.Any(x => x.Equals(name, StringComparison.OrdinalIgnoreCase)))
                        validRxTargetNames.Add(name);
                    if (!name.StartsWith("PTV", StringComparison.OrdinalIgnoreCase) &&
                        !rxNonPtvTargetNames.Any(x => x.Equals(name, StringComparison.OrdinalIgnoreCase)))
                        rxNonPtvTargetNames.Add(name);

                    foreach (RTPrescriptionConstraint c in cList)
                    {
                        List<string> tmpMsgs = new List<string>();
                        ParsedConstraint pc = ParseStandardTargetConstraint(c, name, tmpMsgs);
                        foreach (string m in tmpMsgs) addIssue(m);

                        if (pc != null)
                        {
                            List<string> boundMsgs = new List<string>();
                            ValidateEthosObjectiveBounds(name, pc, boundMsgs);
                            foreach (string m in boundMsgs) addIssue(m);
                        }
                    }
                }
            }

            if (rx.TargetConstraintsWithoutTargetLevel != null)
            {
                foreach (RTPrescriptionTargetConstraints tc in rx.TargetConstraintsWithoutTargetLevel)
                {
                    string name = NormalizeStructureName(tc.TargetId);
                    if (string.IsNullOrWhiteSpace(name))
                        continue;

                    if (validTargetTotalDoseGy.ContainsKey(name))
                    {
                        if (tc.Constraints != null)
                        {
                            foreach (RTPrescriptionConstraint c in tc.Constraints)
                            {
                                List<string> tmpMsgs = new List<string>();
                                ParsedConstraint pc = ParseStandardTargetConstraint(c, name, tmpMsgs);
                                foreach (string m in tmpMsgs) addIssue(m);

                                if (pc != null)
                                {
                                    List<string> boundMsgs = new List<string>();
                                    ValidateEthosObjectiveBounds(name, pc, boundMsgs);
                                    foreach (string m in boundMsgs) addIssue(m);
                                }
                            }
                        }
                    }
                    else
                    {
                        skippedTargetKeys.Add(CanonicalAliasKey(name));
                        addIssue($"[{name}] -> Has coverage constraint(s) in Rx without prescribed Dose/Fractions (TargetConstraintsWithoutTargetLevel).");
                    }
                }
            }

            List<double> distinctRxDoseLevelsGy = validTargetTotalDoseGy.Values
                .Where(d => d > 0)
                .Select(Truncate2Decimals)
                .Distinct()
                .OrderBy(d => d)
                .ToList();

            // Check OAR duplicate single-instance codes AND OAR constraints
            List<string> expandedOarNames = new List<string>();
            Dictionary<string, string> seenSingleInstanceCodes = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

            if (rx.OrgansAtRisk != null)
            {
                foreach (RTPrescriptionOrganAtRisk oar in rx.OrgansAtRisk)
                {
                    PairedOrganSpec compositePair;
                    List<string> names = ExpandAndNormalizeOarNames(oar.OrganAtRiskId, out compositePair);

                    foreach (string oarName in names)
                    {
                        if (string.IsNullOrWhiteSpace(oarName))
                            continue;

                        // Single-instance OAR uniqueness check
                        EthosCategory resolvedCat;
                        CodeDefinition resolvedCode = StructureRegistry.PreviewCodeForName(oarName, isFromOarList: true, isFormulaDerived: false, out resolvedCat);
                        if (!StructureRegistry.IsMultiInstanceAllowed(resolvedCode))
                        {
                            string codeKey = StructureRegistry.GetCodeKey(resolvedCode);
                            string existingName;
                            if (seenSingleInstanceCodes.TryGetValue(codeKey, out existingName))
                            {
                                addIssue($"[{oarName}] -> Duplicate OAR in Rx (Ethos code '{resolvedCode.Code}' / '{resolvedCode.Meaning}' already used by '{existingName}'). Only one instance is allowed in Ethos XML; duplicate entry will be skipped if you continue.");
                                continue;
                            }
                            seenSingleInstanceCodes[codeKey] = oarName;
                        }

                        if (!expandedOarNames.Any(x => x.Equals(oarName, StringComparison.OrdinalIgnoreCase)))
                            expandedOarNames.Add(oarName);

                        if (oar.Constraints == null)
                            continue;

                        foreach (RTPrescriptionConstraint c in oar.Constraints)
                        {
                            string v1 = SafeValueToString(c.Value1);
                            string v2 = SafeValueToString(c.Value2);
                            if (string.IsNullOrWhiteSpace(v1) && string.IsNullOrWhiteSpace(v2))
                                continue;

                            List<string> tmpMsgs = new List<string>();
                            ParsedConstraint pc = ParseOarConstraint(
                                c,
                                oarName,
                                activeStructureSet,
                                distinctRxDoseLevelsGy,
                                rxNonPtvTargetNames,
                                tmpMsgs);

                            foreach (string m in tmpMsgs) addIssue(m);

                            if (pc != null)
                            {
                                List<string> boundMsgs = new List<string>();
                                ValidateEthosObjectiveBounds(oarName, pc, boundMsgs);
                                foreach (string m in boundMsgs) addIssue(m);
                            }
                        }
                    }
                }
            }

            // Check Rx structure existence in active StructureSet (excluding formula-derivable structures)
            if (activeStructureSet == null)
            {
                addIssue("[StructureSet] -> No active StructureSet is loaded in Eclipse; cannot verify Rx structures or compute MVS volumes.");
            }
            else
            {
                bool hasAnyBaseTargetInSs = activeStructureSet.Structures != null &&
                    activeStructureSet.Structures.Any(s =>
                        s.HasSegment && !s.IsEmpty &&
                        (s.Id.StartsWith("GTV", StringComparison.OrdinalIgnoreCase) ||
                         s.Id.StartsWith("CTV", StringComparison.OrdinalIgnoreCase) ||
                         s.Id.StartsWith("ITV", StringComparison.OrdinalIgnoreCase) ||
                         s.Id.StartsWith("IGTV", StringComparison.OrdinalIgnoreCase) ||
                         s.DicomType.Equals("GTV", StringComparison.OrdinalIgnoreCase) ||
                         s.DicomType.Equals("CTV", StringComparison.OrdinalIgnoreCase)));

                foreach (string targetName in validRxTargetNames)
                {
                    if (skippedTargetKeys.Contains(CanonicalAliasKey(targetName)))
                        continue;

                    if (StructureExistsNonEmptyInSet(activeStructureSet, targetName))
                        continue;

                    if (targetName.StartsWith("PTV", StringComparison.OrdinalIgnoreCase) && hasAnyBaseTargetInSs)
                        continue;

                    addIssue($"[{targetName}] -> Rx target not found (or empty) in active StructureSet.");
                }

                foreach (string oarName in expandedOarNames)
                {
                    if (StructureExistsNonEmptyInSet(activeStructureSet, oarName))
                        continue;

                    string canonical = CanonicalAliasKey(oarName);

                    PairedOrganSpec compositeSpec = FindPairedOrganByCompositeKey(canonical);
                    if (compositeSpec != null)
                    {
                        bool hasL = StructureExistsNonEmptyInSet(activeStructureSet, compositeSpec.LeftName);
                        bool hasR = StructureExistsNonEmptyInSet(activeStructureSet, compositeSpec.RightName);
                        if (!hasL || !hasR)
                        {
                            List<string> missingSides = new List<string>();
                            if (!hasL) missingSides.Add(compositeSpec.LeftName);
                            if (!hasR) missingSides.Add(compositeSpec.RightName);
                            addIssue($"[{oarName}] -> Not found in active StructureSet, and required component structure(s) missing: {string.Join(", ", missingSides)}.");
                        }
                        continue;
                    }

                    if (canonical.Equals("liver-gtvs", StringComparison.OrdinalIgnoreCase))
                    {
                        if (!StructureExistsNonEmptyInSet(activeStructureSet, "Liver"))
                        {
                            addIssue($"[{oarName}] -> Not found in active StructureSet, and base structure 'Liver' is also missing.");
                        }
                        continue;
                    }

                    if (canonical.Equals("lungs-gtvs", StringComparison.OrdinalIgnoreCase))
                    {
                        bool hasBothLungs = StructureExistsNonEmptyInSet(activeStructureSet, "Both_lungs");
                        bool hasLungL = StructureExistsNonEmptyInSet(activeStructureSet, "Lung_L");
                        bool hasLungR = StructureExistsNonEmptyInSet(activeStructureSet, "Lung_R");
                        if (!hasBothLungs && (!hasLungL || !hasLungR))
                        {
                            List<string> missingSides = new List<string>();
                            if (!hasLungL) missingSides.Add("Lung_L");
                            if (!hasLungR) missingSides.Add("Lung_R");
                            addIssue($"[{oarName}] -> Not found in active StructureSet, and base lung structure(s) missing: {string.Join(", ", missingSides)}.");
                        }
                        continue;
                    }

                    if (canonical.Equals("chbt", StringComparison.OrdinalIgnoreCase))
                    {
                        if (!StructureExistsNonEmptyInSet(activeStructureSet, "Portal_Vein"))
                        {
                            addIssue($"[{oarName}] -> Not found in active StructureSet, and base structure 'Portal_Vein' is also missing.");
                        }
                        continue;
                    }

                    if (IsFormulaDerivableName(oarName))
                        continue;

                    addIssue($"[{oarName}] -> Rx structure not found (or empty) in active StructureSet.");
                }
            }

            return issues;
        }

        private string BuildRxReferenceSummary(RTPrescription rx, string rxName, int fractions)
        {
            StringBuilder sb = new StringBuilder();
            string tech = !string.IsNullOrWhiteSpace(rx.Technique) ? rx.Technique.Trim() : "(None)";
            sb.AppendLine($"Rx: {rxName} | Technique: {tech} | Site: {rx.Site} | Fractions: {(fractions > 0 ? fractions.ToString(CultureInfo.InvariantCulture) : "MISSING")}");

            List<string> targetNames = new List<string>();
            if (rx.Targets != null)
            {
                foreach (RTPrescriptionTarget t in rx.Targets)
                {
                    double fxGy = DoseValueToGy(t.DosePerFraction);
                    int tFx = t.NumberOfFractions > 0 ? t.NumberOfFractions : fractions;
                    string doseInfo = (!double.IsNaN(fxGy) && fxGy > 0 && tFx > 0)
                        ? $" ({Format2Decimals(fxGy * tFx)} Gy / {tFx} Fx)"
                        : " (MISSING dose/fx)";
                    targetNames.Add(NormalizeStructureName(t.TargetId) + doseInfo);
                }
            }
            if (rx.TargetConstraintsWithoutTargetLevel != null)
            {
                foreach (RTPrescriptionTargetConstraints tc in rx.TargetConstraintsWithoutTargetLevel)
                {
                    targetNames.Add(NormalizeStructureName(tc.TargetId) + " (NO dose level - will skip)");
                }
            }
            sb.AppendLine("Targets: " + (targetNames.Count > 0 ? string.Join(", ", targetNames) : "(None)"));

            List<string> oarNames = new List<string>();
            if (rx.OrgansAtRisk != null)
            {
                foreach (RTPrescriptionOrganAtRisk o in rx.OrgansAtRisk)
                {
                    PairedOrganSpec compositePair;
                    oarNames.AddRange(ExpandAndNormalizeOarNames(o.OrganAtRiskId, out compositePair));
                }
            }
            sb.AppendLine("OARs: " + (oarNames.Count > 0 ? string.Join(", ", oarNames.Distinct(StringComparer.OrdinalIgnoreCase)) : "(None)"));

            if (!string.IsNullOrWhiteSpace(rx.Notes))
            {
                sb.AppendLine("Rx Notes (not exported to XML): " + rx.Notes.Trim());
            }

            return sb.ToString().TrimEnd();
        }

        private class RxValidationContext
        {
            public HashSet<string> RxCanonicalKeys = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            public HashSet<string> RxOarSingleInstanceCodeKeys = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            public HashSet<string> RxTargetExactNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            public HashSet<string> StructureSetExactIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            public HashSet<string> StructureSetCanonicalKeys = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            public HashSet<string> StructureSetOarSingleInstanceCodeKeys = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            public List<string> StructureSetTargetIds = new List<string>();
            public List<string> RxTargetNames = new List<string>();

            public bool ContainsStructure(string rawName)
            {
                if (string.IsNullOrWhiteSpace(rawName))
                    return false;

                string clean = NormalizeStructureName(rawName);
                if (RxCanonicalKeys.Contains(CanonicalAliasKey(clean)))
                    return true;

                EthosCategory cat;
                CodeDefinition code = StructureRegistry.PreviewCodeForName(clean, isFromOarList: true, isFormulaDerived: false, out cat);
                if (cat != EthosCategory.Target && !StructureRegistry.IsMultiInstanceAllowed(code))
                {
                    if (RxOarSingleInstanceCodeKeys.Contains(StructureRegistry.GetCodeKey(code)))
                        return true;
                }

                return false;
            }

            // Checks whether a non-target structure exists in Rx OR active StructureSet
            // (supports exact IDs, normalized OAR aliases like Rt_Lung -> Lung_R, and single-instance catalog codes).
            public bool ContainsFormulaSourceStructure(string rawName)
            {
                if (string.IsNullOrWhiteSpace(rawName))
                    return false;

                string trimmed = rawName.Trim();
                if (trimmed.Equals("BODY", StringComparison.OrdinalIgnoreCase) ||
                    trimmed.Equals("External", StringComparison.OrdinalIgnoreCase))
                    return true;

                if (ContainsStructure(trimmed) || ContainsExactStructureSetId(trimmed))
                    return true;

                string clean = NormalizeStructureName(trimmed);
                if (StructureSetCanonicalKeys.Contains(CanonicalAliasKey(clean)))
                    return true;

                EthosCategory cat;
                CodeDefinition code = StructureRegistry.PreviewCodeForName(clean, isFromOarList: true, isFormulaDerived: false, out cat);
                if (cat != EthosCategory.Target && !StructureRegistry.IsMultiInstanceAllowed(code))
                {
                    if (StructureSetOarSingleInstanceCodeKeys.Contains(StructureRegistry.GetCodeKey(code)))
                        return true;
                }

                return false;
            }

            // Case-insensitive exact match against active StructureSet IDs
            public bool ContainsExactStructureSetId(string rawName)
            {
                if (string.IsNullOrWhiteSpace(rawName))
                    return false;
                return StructureSetExactIds.Contains(rawName.Trim());
            }

            // Case-insensitive exact match against Rx target names
            public bool ContainsExactRxTarget(string rawName)
            {
                if (string.IsNullOrWhiteSpace(rawName))
                    return false;
                string trimmed = rawName.Trim();
                return RxTargetExactNames.Contains(trimmed) ||
                       RxTargetExactNames.Contains(NormalizeStructureName(trimmed));
            }
        }

        private RxValidationContext BuildRxValidationContext(RTPrescription rx, int rxFractions, StructureSet activeStructureSet)
        {
            RxValidationContext ctx = new RxValidationContext();
            HashSet<string> validLeveledTargets = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            Action<string, HashSet<string>, HashSet<string>> registerCanonicalAndCode = (rawOar, keySet, codeSet) =>
            {
                if (string.IsNullOrWhiteSpace(rawOar))
                    return;

                string clean = NormalizeStructureName(rawOar);
                if (string.IsNullOrWhiteSpace(clean))
                    return;

                keySet.Add(CanonicalAliasKey(clean));

                EthosCategory cat;
                CodeDefinition code = StructureRegistry.PreviewCodeForName(clean, isFromOarList: true, isFormulaDerived: false, out cat);
                if (cat != EthosCategory.Target && !StructureRegistry.IsMultiInstanceAllowed(code))
                {
                    codeSet.Add(StructureRegistry.GetCodeKey(code));
                }
            };

            if (activeStructureSet != null && activeStructureSet.Structures != null)
            {
                foreach (Structure s in activeStructureSet.Structures)
                {
                    if (s == null || string.IsNullOrWhiteSpace(s.Id))
                        continue;
                    string exactId = s.Id.Trim();
                    ctx.StructureSetExactIds.Add(exactId);
                    ctx.StructureSetCanonicalKeys.Add(CanonicalAliasKey(NormalizeStructureName(exactId)));

                    if (IsTargetStructureName(exactId))
                    {
                        if (!ctx.StructureSetTargetIds.Any(x => x.Equals(exactId, StringComparison.OrdinalIgnoreCase)))
                        {
                            ctx.StructureSetTargetIds.Add(exactId);
                        }
                    }
                    else
                    {
                        PairedOrganSpec ssCompositePair;
                        List<string> ssExpanded = ExpandAndNormalizeOarNames(exactId, out ssCompositePair);
                        if (ssCompositePair != null)
                        {
                            registerCanonicalAndCode(ssCompositePair.LeftName, ctx.StructureSetCanonicalKeys, ctx.StructureSetOarSingleInstanceCodeKeys);
                            registerCanonicalAndCode(ssCompositePair.RightName, ctx.StructureSetCanonicalKeys, ctx.StructureSetOarSingleInstanceCodeKeys);
                        }
                        foreach (string ssName in ssExpanded)
                        {
                            registerCanonicalAndCode(ssName, ctx.StructureSetCanonicalKeys, ctx.StructureSetOarSingleInstanceCodeKeys);
                        }
                    }
                }
            }

            if (rx.Targets != null)
            {
                foreach (RTPrescriptionTarget t in rx.Targets)
                {
                    string name = NormalizeStructureName(t.TargetId);
                    if (string.IsNullOrWhiteSpace(name))
                        continue;

                    double fxGy = DoseValueToGy(t.DosePerFraction);
                    int tFx = t.NumberOfFractions > 0 ? t.NumberOfFractions : rxFractions;
                    bool hasValidDoseAndFx = !double.IsNaN(fxGy) && fxGy > 0 && tFx > 0;
                    bool hasConstraints = HasAnyPopulatedConstraint(t.Constraints);

                    if (!hasValidDoseAndFx && (hasConstraints || name.StartsWith("PTV", StringComparison.OrdinalIgnoreCase)))
                        continue;

                    if (hasValidDoseAndFx)
                        validLeveledTargets.Add(name);

                    ctx.RxCanonicalKeys.Add(CanonicalAliasKey(name));
                    ctx.RxTargetExactNames.Add((t.TargetId ?? string.Empty).Trim());
                    ctx.RxTargetExactNames.Add(name);
                    if (!ctx.RxTargetNames.Any(x => x.Equals(name, StringComparison.OrdinalIgnoreCase)))
                        ctx.RxTargetNames.Add(name);
                }
            }

            if (rx.TargetConstraintsWithoutTargetLevel != null)
            {
                foreach (RTPrescriptionTargetConstraints tc in rx.TargetConstraintsWithoutTargetLevel)
                {
                    string name = NormalizeStructureName(tc.TargetId);
                    if (!string.IsNullOrWhiteSpace(name) && validLeveledTargets.Contains(name))
                    {
                        ctx.RxCanonicalKeys.Add(CanonicalAliasKey(name));
                        ctx.RxTargetExactNames.Add((tc.TargetId ?? string.Empty).Trim());
                        ctx.RxTargetExactNames.Add(name);
                        if (!ctx.RxTargetNames.Any(x => x.Equals(name, StringComparison.OrdinalIgnoreCase)))
                            ctx.RxTargetNames.Add(name);
                    }
                }
            }

            if (rx.OrgansAtRisk != null)
            {
                foreach (RTPrescriptionOrganAtRisk oar in rx.OrgansAtRisk)
                {
                    PairedOrganSpec compositePair;
                    List<string> expanded = ExpandAndNormalizeOarNames(oar.OrganAtRiskId, out compositePair);

                    if (compositePair != null)
                    {
                        registerCanonicalAndCode(compositePair.LeftName, ctx.StructureSetCanonicalKeys, ctx.StructureSetOarSingleInstanceCodeKeys);
                        registerCanonicalAndCode(compositePair.RightName, ctx.StructureSetCanonicalKeys, ctx.StructureSetOarSingleInstanceCodeKeys);
                    }

                    foreach (string oarName in expanded)
                    {
                        if (string.IsNullOrWhiteSpace(oarName))
                            continue;

                        string canonical = CanonicalAliasKey(oarName);
                        ctx.RxCanonicalKeys.Add(canonical);

                        EthosCategory cat;
                        CodeDefinition code = StructureRegistry.PreviewCodeForName(oarName, isFromOarList: true, isFormulaDerived: false, out cat);
                        if (cat != EthosCategory.Target && !StructureRegistry.IsMultiInstanceAllowed(code))
                        {
                            ctx.RxOarSingleInstanceCodeKeys.Add(StructureRegistry.GetCodeKey(code));
                        }
                    }
                }
            }

            return ctx;
        }

        #endregion

        #region 2. WPF Rx Picker, Unified Config Window, Help & Summary Dialogs

        private DraftRxCandidate ShowRxPickerDialog(List<DraftRxCandidate> candidates)
        {
            Window win = new Window
            {
                Title = "Rx2EthosAdaptive - Select Draft Prescription to Export",
                Width = 860,
                Height = 420,
                WindowStartupLocation = WindowStartupLocation.CenterScreen,
                ResizeMode = ResizeMode.CanResize
            };

            Grid root = new Grid { Margin = new Thickness(12) };
            root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
            root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

            TextBlock header = new TextBlock
            {
                Text = $"Multiple Draft prescriptions ({candidates.Count}) were found for this patient.\nSelect ONE prescription to export to Ethos XML (one XML file per prescription):",
                TextWrapping = TextWrapping.Wrap,
                FontWeight = FontWeights.SemiBold,
                Margin = new Thickness(0, 0, 0, 8)
            };
            Grid.SetRow(header, 0);
            root.Children.Add(header);

            ListBox rxListBox = new ListBox
            {
                SelectionMode = SelectionMode.Single,
                FontFamily = new FontFamily("Consolas"),
                FontSize = 12,
                Margin = new Thickness(0, 0, 0, 10)
            };

            foreach (DraftRxCandidate cand in candidates)
            {
                rxListBox.Items.Add(new ListBoxItem
                {
                    Content = cand.DisplayLabel,
                    Tag = cand,
                    Padding = new Thickness(4)
                });
            }
            if (rxListBox.Items.Count > 0)
            {
                rxListBox.SelectedIndex = 0;
            }

            Grid.SetRow(rxListBox, 1);
            root.Children.Add(rxListBox);

            StackPanel btnPanel = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                HorizontalAlignment = HorizontalAlignment.Right
            };
            Button btnSelect = new Button
            {
                Content = "Export Selected Rx",
                Width = 150,
                Height = 30,
                Margin = new Thickness(0, 0, 8, 0),
                IsDefault = true
            };
            Button btnCancel = new Button
            {
                Content = "Cancel",
                Width = 100,
                Height = 30,
                IsCancel = true
            };

            DraftRxCandidate chosen = null;
            Action confirmSelection = () =>
            {
                ListBoxItem selectedItem = rxListBox.SelectedItem as ListBoxItem;
                if (selectedItem == null || !(selectedItem.Tag is DraftRxCandidate))
                {
                    MessageBox.Show("Please select one Draft prescription first.", "Select Prescription", MessageBoxButton.OK, MessageBoxImage.Warning);
                    return;
                }
                chosen = (DraftRxCandidate)selectedItem.Tag;
                win.DialogResult = true;
                win.Close();
            };

            btnSelect.Click += (s, e) => confirmSelection();
            rxListBox.MouseDoubleClick += (s, e) => confirmSelection();
            btnCancel.Click += (s, e) =>
            {
                chosen = null;
                win.DialogResult = false;
                win.Close();
            };

            btnPanel.Children.Add(btnSelect);
            btnPanel.Children.Add(btnCancel);
            Grid.SetRow(btnPanel, 2);
            root.Children.Add(btnPanel);

            win.Content = root;
            win.ShowDialog();
            return chosen;
        }

        private class DryRunValidationResult
        {
            public List<string> FatalErrors = new List<string>();
            public List<string> SkippableWarnings = new List<string>();
            public ParsedUserNotes FilteredNotes;
        }

        private class InputDialogResult
        {
            public ParsedUserNotes FilteredNotes;
            public List<string> SkippableWarnings = new List<string>();
            public string RawNotesText = string.Empty;
        }

        // One-way SHA-256 key of Patient.Id + Rx.Id so no MRN/PHI is written to %LocalAppData%
        private static string ComputePatientRxHash(string patientId, string rxId)
        {
            string combined = $"{(patientId ?? string.Empty).Trim()}|{(rxId ?? string.Empty).Trim()}";
            using (SHA256 sha = SHA256.Create())
            {
                byte[] bytes = sha.ComputeHash(Encoding.UTF8.GetBytes(combined));
                StringBuilder sb = new StringBuilder(bytes.Length * 2);
                foreach (byte b in bytes)
                {
                    sb.Append(b.ToString("x2", CultureInfo.InvariantCulture));
                }
                return sb.ToString();
            }
        }

        private static string GetLastInputFilePath()
        {
            string appData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
            return Path.Combine(appData, "Rx2EthosAdaptive", "last_input.txt");
        }

        // Returns the last saved editor text ONLY when the stored SHA-256 hash matches the current patient & Rx.
        private static string TryLoadLastInputForKey(string expectedHash, string overrideFilePath = null)
        {
            if (string.IsNullOrWhiteSpace(expectedHash))
                return null;

            try
            {
                string path = string.IsNullOrWhiteSpace(overrideFilePath) ? GetLastInputFilePath() : overrideFilePath;
                if (!File.Exists(path))
                    return null;

                string content = File.ReadAllText(path, Encoding.UTF8);
                int nlIdx = content.IndexOf('\n');
                if (nlIdx < 0)
                    return null;

                string storedHash = content.Substring(0, nlIdx).Trim();
                if (!storedHash.Equals(expectedHash.Trim(), StringComparison.OrdinalIgnoreCase))
                    return null;

                string body = content.Substring(nlIdx + 1);
                return string.IsNullOrWhiteSpace(body) ? null : body;
            }
            catch
            {
                return null;
            }
        }

        private static void TrySaveLastInputForKey(string hash, string rawNotesText, string overrideFilePath = null)
        {
            if (string.IsNullOrWhiteSpace(hash) || string.IsNullOrWhiteSpace(rawNotesText))
                return;

            try
            {
                string path = string.IsNullOrWhiteSpace(overrideFilePath) ? GetLastInputFilePath() : overrideFilePath;
                string dir = Path.GetDirectoryName(path);
                if (!string.IsNullOrEmpty(dir) && !Directory.Exists(dir))
                {
                    Directory.CreateDirectory(dir);
                }

                File.WriteAllText(path, hash.Trim() + "\n" + rawNotesText, new UTF8Encoding(false));
            }
            catch
            {
                // Ignore local profile write errors (e.g., locked or read-only Citrix folder)
            }
        }

        // Complete alphabetically sorted Ethos [Anatomy] presets for live editor autocomplete
        private static readonly string[] AnatomyAutocompletePresets = new[]
        {
            "Abdomen, Adrenal Gland, Left",
            "Abdomen, Adrenal Gland, Right",
            "Abdomen, Kidney, Left",
            "Abdomen, Kidney, Right",
            "Abdomen, Liver, None",
            "Abdomen, Lower esophagus, Left",
            "Abdomen, Other Abdomen, None",
            "Abdomen, Pancreas, None",
            "Abdomen, Paraaortic, Left",
            "Abdomen, Stomach, Left",
            "Head and Neck, Hypopharynx, None",
            "Head and Neck, Larynx, None",
            "Head and Neck, Nasopharynx, None",
            "Head and Neck, Oropharynx, None",
            "Head and Neck, Other Head and Neck, Bilateral",
            "Pelvis, Anus, None",
            "Pelvis, Bladder, None",
            "Pelvis, Cervix, None",
            "Pelvis, Other Pelvis, None",
            "Pelvis, Prostate, None",
            "Pelvis, Rectum, None",
            "Pelvis, Uterus, None",
            "Thorax, Breast, Left",
            "Thorax, Breast, Right",
            "Thorax, Esophagus, None",
            "Thorax, Lung, Left",
            "Thorax, Lung, Right",
            "Thorax, Mediastinum, None",
            "Thorax, Other Thorax, None",
            "Thorax, Ribs, None"
        };

        private static readonly string[] FormulaBuiltInAutocompleteTokens = new[]
        {
            "BODY",
            "CTV[i]", "CTVs",
            "GTV[i]", "GTVs",
            "ITV[i]", "ITVs",
            "PTV[i]", "PTVs",
            "Targets"
        };

        private static readonly AutocompleteCandidate[] FormulaFunctionSnippetCandidates = new[]
        {
            CreateSnippetCandidate("AsymMargin(${Structure}, L=${0mm}, R=${0mm}, A=${0mm}, P=${0mm}, S=${0mm}, I=${0mm})"),
            CreateSnippetCandidate("AxisSymMargin(${Structure}, Lat=${0mm}, AP=${0mm}, SI=${0mm})"),
            CreateSnippetCandidate("Ring(${Structure}, ${inner_mm}, ${outer_mm})")
        };

        private static readonly AutocompleteCandidate[] FormulaIterativePtvSnippetCandidates = new[]
        {
            CreateSnippetCandidate("PTV[i] = GTV[i] + ${0} mm", "PTV[i] = 1_GTV"),
            CreateSnippetCandidate("PTV[i] = CTV[i] + ${0} mm", "PTV[i] = 2_CTV"),
            CreateSnippetCandidate("PTV[i] = ITV[i] + ${0} mm", "PTV[i] = 3_ITV")
        };

        private enum AutocompleteSection
        {
            None,
            Anatomy,
            Formula,
            Priority
        }

        private class SnippetTabStop
        {
            public int RelativeStart;
            public int Length;
        }

        private class AutocompleteCandidate
        {
            public string DisplayText = string.Empty;
            public string InsertText = string.Empty;
            public string SortKey = string.Empty;
            public List<SnippetTabStop> TabStops;

            public bool HasTabStops
            {
                get { return TabStops != null && TabStops.Count > 0; }
            }

            public override string ToString()
            {
                return DisplayText;
            }
        }

        private class SnippetField
        {
            public int Start;
            public int Length;
            public int End
            {
                get { return Start + Length; }
            }
        }

        private class ActiveSnippetSession
        {
            public int RangeStart;
            public int RangeEnd;
            public List<SnippetField> Fields = new List<SnippetField>();
            public int CurrentFieldIndex;

            public static ActiveSnippetSession Create(int insertOffset, AutocompleteCandidate candidate)
            {
                if (candidate == null || !candidate.HasTabStops)
                    return null;

                ActiveSnippetSession session = new ActiveSnippetSession
                {
                    RangeStart = insertOffset,
                    RangeEnd = insertOffset + candidate.InsertText.Length,
                    CurrentFieldIndex = 0
                };

                foreach (SnippetTabStop stop in candidate.TabStops)
                {
                    session.Fields.Add(new SnippetField
                    {
                        Start = insertOffset + stop.RelativeStart,
                        Length = stop.Length
                    });
                }

                return session;
            }

            public bool IsExactFieldSelection(int selStart, int selLength)
            {
                foreach (SnippetField f in Fields)
                {
                    if (f.Start == selStart && f.Length == selLength)
                        return true;
                }
                return false;
            }

            public int FindContainingFieldIndex(int selStart, int selEnd)
            {
                for (int i = 0; i < Fields.Count; i++)
                {
                    if (selStart >= Fields[i].Start && selEnd <= Fields[i].End)
                        return i;
                }
                return -1;
            }

            public bool ApplyEdit(int offset, int removedLength, int addedLength)
            {
                int oldEnd = offset + removedLength;
                int delta = addedLength - removedLength;

                // Edit outside snippet bounds cancels the active session
                if (offset < RangeStart || oldEnd > RangeEnd)
                    return false;

                int containingIdx = FindContainingFieldIndex(offset, oldEnd);
                if (containingIdx >= 0)
                {
                    Fields[containingIdx].Length += delta;
                    if (Fields[containingIdx].Length < 0)
                        return false;

                    for (int i = containingIdx + 1; i < Fields.Count; i++)
                    {
                        Fields[i].Start += delta;
                    }
                    RangeEnd += delta;
                    CurrentFieldIndex = containingIdx;
                    return RangeEnd >= RangeStart;
                }

                // Edit between fields: cancel if it partially crosses any field boundary
                for (int i = 0; i < Fields.Count; i++)
                {
                    SnippetField f = Fields[i];
                    if (offset < f.End && oldEnd > f.Start)
                        return false;
                }

                for (int i = 0; i < Fields.Count; i++)
                {
                    if (Fields[i].Start >= oldEnd)
                        Fields[i].Start += delta;
                }
                RangeEnd += delta;
                return RangeEnd >= RangeStart;
            }
        }

        private static AutocompleteCandidate CreatePlainCandidate(string text)
        {
            return new AutocompleteCandidate
            {
                DisplayText = text,
                InsertText = text,
                SortKey = text
            };
        }

        private static AutocompleteCandidate CreateSnippetCandidate(string markedTemplate, string sortKey = null)
        {
            StringBuilder sb = new StringBuilder();
            List<SnippetTabStop> stops = new List<SnippetTabStop>();

            int i = 0;
            while (i < markedTemplate.Length)
            {
                if (i + 1 < markedTemplate.Length && markedTemplate[i] == '$' && markedTemplate[i + 1] == '{')
                {
                    int closeBrace = markedTemplate.IndexOf('}', i + 2);
                    if (closeBrace > i + 2)
                    {
                        string placeholder = markedTemplate.Substring(i + 2, closeBrace - (i + 2));
                        int relStart = sb.Length;
                        sb.Append(placeholder);
                        stops.Add(new SnippetTabStop
                        {
                            RelativeStart = relStart,
                            Length = placeholder.Length
                        });
                        i = closeBrace + 1;
                        continue;
                    }
                }

                sb.Append(markedTemplate[i]);
                i++;
            }

            string text = sb.ToString();
            return new AutocompleteCandidate
            {
                DisplayText = text,
                InsertText = text,
                SortKey = string.IsNullOrEmpty(sortKey) ? text : sortKey,
                TabStops = stops
            };
        }

        private class AutocompleteQuery
        {
            public AutocompleteSection Section = AutocompleteSection.None;
            public int TokenStart;
            public int TokenLength;
            public string Prefix = string.Empty;
            public List<AutocompleteCandidate> Candidates = new List<AutocompleteCandidate>();
        }

        // Collects catalog-transferred XML structure names from Rx and active StructureSet for editor autocomplete
        private static List<string> BuildAutocompleteBaseStructures(RTPrescription rx, StructureSet activeStructureSet)
        {
            HashSet<string> seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            List<string> results = new List<string>();

            Action<string> addUnique = name =>
            {
                if (!string.IsNullOrWhiteSpace(name) && seen.Add(name))
                {
                    results.Add(name);
                }
            };

            Action<string> addTransformedOar = rawName =>
            {
                if (string.IsNullOrWhiteSpace(rawName))
                    return;

                PairedOrganSpec compositePair;
                List<string> expanded = ExpandAndNormalizeOarNames(rawName, out compositePair);
                if (compositePair != null)
                {
                    addUnique(compositePair.LeftName);
                    addUnique(compositePair.RightName);
                }

                foreach (string name in expanded)
                {
                    addUnique(name);
                    string canonical = CanonicalAliasKey(name);
                    if (canonical.Equals("chbt", StringComparison.OrdinalIgnoreCase))
                    {
                        addUnique("Portal_Vein");
                    }
                    else if (canonical.Equals("liver-gtvs", StringComparison.OrdinalIgnoreCase))
                    {
                        addUnique("Liver");
                    }
                    else if (canonical.Equals("lungs-gtvs", StringComparison.OrdinalIgnoreCase))
                    {
                        addUnique("Lung_L");
                        addUnique("Lung_R");
                    }
                }
            };

            if (rx != null)
            {
                if (rx.Targets != null)
                {
                    foreach (RTPrescriptionTarget t in rx.Targets)
                    {
                        addUnique(NormalizeStructureName(t.TargetId));
                    }
                }

                if (rx.TargetConstraintsWithoutTargetLevel != null)
                {
                    foreach (RTPrescriptionTargetConstraints tc in rx.TargetConstraintsWithoutTargetLevel)
                    {
                        addUnique(NormalizeStructureName(tc.TargetId));
                    }
                }

                if (rx.OrgansAtRisk != null)
                {
                    foreach (RTPrescriptionOrganAtRisk oar in rx.OrgansAtRisk)
                    {
                        addTransformedOar(oar.OrganAtRiskId);
                    }
                }
            }

            if (activeStructureSet != null && activeStructureSet.Structures != null)
            {
                foreach (Structure s in activeStructureSet.Structures)
                {
                    if (s == null || string.IsNullOrWhiteSpace(s.Id))
                        continue;

                    string exactId = s.Id.Trim();
                    if (IsTargetStructureName(exactId))
                    {
                        addUnique(NormalizeStructureName(exactId));
                    }
                    else
                    {
                        addTransformedOar(exactId);
                    }
                }
            }

            results.Sort(StringComparer.OrdinalIgnoreCase);
            return results;
        }

        // Builds only the priority group shortcuts applicable to the given patient structure list
        // (e.g., Lung_each/Lungs only when lung structures exist; CTVs/ITVs/GTVs/PTVs/Targets only when matching targets exist).
        private static List<string> BuildApplicablePriorityGroupShortcuts(IEnumerable<string> availableStructures)
        {
            List<string> shortcuts = new List<string>();
            if (availableStructures == null)
                return shortcuts;

            HashSet<string> canonicalSet = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            HashSet<string> singleCodeKeys = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            List<string> targetNames = new List<string>();

            foreach (string raw in availableStructures)
            {
                if (string.IsNullOrWhiteSpace(raw))
                    continue;

                string clean = NormalizeStructureName(raw);
                if (string.IsNullOrWhiteSpace(clean))
                    continue;

                canonicalSet.Add(CanonicalAliasKey(clean));
                if (IsTargetStructureName(clean))
                {
                    targetNames.Add(clean);
                }
                else
                {
                    EthosCategory cat;
                    CodeDefinition code = StructureRegistry.PreviewCodeForName(clean, isFromOarList: true, isFormulaDerived: false, out cat);
                    if (cat != EthosCategory.Target && !StructureRegistry.IsMultiInstanceAllowed(code))
                    {
                        singleCodeKeys.Add(StructureRegistry.GetCodeKey(code));
                    }
                }
            }

            if (DoesTargetMacroMatchAny("Targets", targetNames)) shortcuts.Add("Targets");
            if (DoesTargetMacroMatchAny("PTVs", targetNames)) shortcuts.Add("PTVs");
            if (DoesTargetMacroMatchAny("GTVs", targetNames)) shortcuts.Add("GTVs");
            if (DoesTargetMacroMatchAny("CTVs", targetNames)) shortcuts.Add("CTVs");
            if (DoesTargetMacroMatchAny("ITVs", targetNames)) shortcuts.Add("ITVs");

            foreach (PairedOrganSpec spec in PairedOrgans)
            {
                bool hasLeftOrRight =
                    canonicalSet.Contains(CanonicalAliasKey(spec.LeftName)) ||
                    canonicalSet.Contains(CanonicalAliasKey(spec.RightName)) ||
                    singleCodeKeys.Contains("FMA|" + spec.LeftCode) ||
                    singleCodeKeys.Contains("FMA|" + spec.RightCode) ||
                    singleCodeKeys.Contains("99VMS_STRUCTCODE|" + spec.LeftCode) ||
                    singleCodeKeys.Contains("99VMS_STRUCTCODE|" + spec.RightCode);

                bool hasComposite =
                    canonicalSet.Contains(CanonicalAliasKey(spec.CompositeName)) ||
                    spec.PluralExact.Any(pk => canonicalSet.Contains(pk)) ||
                    singleCodeKeys.Contains(spec.CompositeSchema + "|" + spec.CompositeCode);

                if (hasLeftOrRight || hasComposite)
                {
                    string eachLabel = char.ToUpperInvariant(spec.KeyPrefix[0]) + spec.KeyPrefix.Substring(1) + "_each";
                    shortcuts.Add(eachLabel);
                }

                if (hasComposite)
                {
                    string pluralLabel;
                    if (spec.KeyPrefix.Equals("hippocampus", StringComparison.OrdinalIgnoreCase))
                        pluralLabel = "Hippocampi";
                    else
                        pluralLabel = char.ToUpperInvariant(spec.KeyPrefix[0]) + spec.KeyPrefix.Substring(1) + "s";

                    shortcuts.Add(pluralLabel);
                }
            }

            return shortcuts;
        }

        private static AutocompleteQuery BuildAutocompleteQuery(
            string text,
            int caretIndex,
            List<string> baseStructures,
            bool forceShowWhenEmpty)
        {
            AutocompleteQuery query = new AutocompleteQuery();
            if (text == null)
                text = string.Empty;

            if (caretIndex < 0) caretIndex = 0;
            if (caretIndex > text.Length) caretIndex = text.Length;

            // Build comment mask so HTML comments <!-- ... --> never trigger autocomplete or section changes
            bool[] inCommentChar = new bool[text.Length];
            bool inComment = false;
            int idx = 0;
            while (idx < text.Length)
            {
                if (!inComment && idx + 3 < text.Length &&
                    text[idx] == '<' && text[idx + 1] == '!' && text[idx + 2] == '-' && text[idx + 3] == '-')
                {
                    inComment = true;
                    for (int k = 0; k < 4; k++) inCommentChar[idx + k] = true;
                    idx += 4;
                    continue;
                }
                if (inComment && idx + 2 < text.Length &&
                    text[idx] == '-' && text[idx + 1] == '-' && text[idx + 2] == '>')
                {
                    for (int k = 0; k < 3; k++) inCommentChar[idx + k] = true;
                    inComment = false;
                    idx += 3;
                    continue;
                }
                inCommentChar[idx] = inComment;
                idx++;
            }

            // If caret sits inside an HTML comment, suppress autocomplete
            if (caretIndex > 0 && caretIndex <= text.Length)
            {
                bool leftInComment = inCommentChar[caretIndex - 1];
                bool rightInComment = caretIndex < text.Length && inCommentChar[caretIndex];
                if (leftInComment && (rightInComment || inComment))
                {
                    // Also check if caret is right after '-->' (closing tag is outside comment)
                    bool justClosedComment = caretIndex >= 3 &&
                        text[caretIndex - 3] == '-' && text[caretIndex - 2] == '-' && text[caretIndex - 1] == '>';
                    if (!justClosedComment)
                        return query;
                }
            }

            // Split lines with exact character ranges
            List<int> lineStarts = new List<int> { 0 };
            for (int i = 0; i < text.Length; i++)
            {
                if (text[i] == '\n')
                {
                    lineStarts.Add(i + 1);
                }
            }

            int currentLineIdx = 0;
            for (int li = 0; li < lineStarts.Count; li++)
            {
                if (lineStarts[li] <= caretIndex)
                    currentLineIdx = li;
                else
                    break;
            }

            AutocompleteSection runningSection = AutocompleteSection.None;
            AutocompleteSection caretSection = AutocompleteSection.None;
            int currentLineTagEnd = -1;
            List<string> priorFormulaLhs = new List<string>();
            List<string> allFormulaLhs = new List<string>();

            for (int li = 0; li < lineStarts.Count; li++)
            {
                int lStart = lineStarts[li];
                int lEnd = (li + 1 < lineStarts.Count) ? lineStarts[li + 1] : text.Length;
                int contentEnd = lEnd;
                while (contentEnd > lStart && (text[contentEnd - 1] == '\r' || text[contentEnd - 1] == '\n'))
                {
                    contentEnd--;
                }

                // Extract non-comment text on this line and track offset of first non-whitespace char
                StringBuilder cleanSb = new StringBuilder();
                int firstNonWsRawIndex = -1;
                for (int p = lStart; p < contentEnd; p++)
                {
                    if (inCommentChar[p])
                        continue;
                    char c = text[p];
                    if (firstNonWsRawIndex < 0 && !char.IsWhiteSpace(c))
                        firstNonWsRawIndex = p;
                    cleanSb.Append(c);
                }

                string cleanLine = cleanSb.ToString().Trim();
                string payloadAfterTag = cleanLine;

                Match tagMatch = Regex.Match(cleanLine, @"^\[(Anatomy|Formula|P1|P2|P3|P4|RP)\](.*)$", RegexOptions.IgnoreCase);
                if (tagMatch.Success)
                {
                    string tagUpper = tagMatch.Groups[1].Value.ToUpperInvariant();
                    if (tagUpper == "ANATOMY")
                        runningSection = AutocompleteSection.Anatomy;
                    else if (tagUpper == "FORMULA")
                        runningSection = AutocompleteSection.Formula;
                    else
                        runningSection = AutocompleteSection.Priority;

                    payloadAfterTag = tagMatch.Groups[2].Value.Trim();

                    if (li == currentLineIdx && firstNonWsRawIndex >= 0)
                    {
                        int closeBracket = text.IndexOf(']', firstNonWsRawIndex);
                        if (closeBracket >= 0 && closeBracket < contentEnd)
                        {
                            currentLineTagEnd = closeBracket + 1;
                        }
                    }
                }

                if (li == currentLineIdx)
                {
                    caretSection = runningSection;
                }

                // Collect LHS structure names from [Formula] lines
                if (runningSection == AutocompleteSection.Formula && !string.IsNullOrWhiteSpace(payloadAfterTag))
                {
                    string normLine = NormalizeFullWidthChars(payloadAfterTag);
                    int eqIdx = normLine.IndexOf('=');
                    if (eqIdx > 0)
                    {
                        string rawLhs = normLine.Substring(0, eqIdx).Trim();
                        if (!string.IsNullOrWhiteSpace(rawLhs) &&
                            rawLhs.IndexOf("[i]", StringComparison.OrdinalIgnoreCase) < 0)
                        {
                            string lhsName = NormalizeStructureName(rawLhs);
                            if (IsChbtAliasKey(NormalizeKey(lhsName)))
                                lhsName = "CHBT";

                            if (!string.IsNullOrWhiteSpace(lhsName))
                            {
                                allFormulaLhs.Add(lhsName);
                                if (li < currentLineIdx)
                                {
                                    priorFormulaLhs.Add(lhsName);
                                }
                            }
                        }
                    }
                }
            }

            if (caretSection == AutocompleteSection.None)
                return query;

            int curLineStart = lineStarts[currentLineIdx];
            int curLineEnd = (currentLineIdx + 1 < lineStarts.Count) ? lineStarts[currentLineIdx + 1] : text.Length;
            int curLineContentEnd = curLineEnd;
            while (curLineContentEnd > curLineStart && (text[curLineContentEnd - 1] == '\r' || text[curLineContentEnd - 1] == '\n'))
            {
                curLineContentEnd--;
            }

            if (currentLineTagEnd >= 0 && caretIndex < currentLineTagEnd)
                return query;

            int contentStart = currentLineTagEnd >= 0 ? currentLineTagEnd : curLineStart;

            int tokenStart;
            if (caretSection == AutocompleteSection.Anatomy)
            {
                tokenStart = contentStart;
                while (tokenStart < caretIndex && (text[tokenStart] == ' ' || text[tokenStart] == '\t'))
                    tokenStart++;
            }
            else if (caretSection == AutocompleteSection.Formula)
            {
                tokenStart = caretIndex;
                while (tokenStart > contentStart)
                {
                    char prev = text[tokenStart - 1];
                    if (prev == ' ' || prev == '\t' || prev == '=' || prev == '(' || prev == ')' ||
                        prev == ',' || prev == '&' || prev == '+' || prev == ';' || prev == '\r' || prev == '\n')
                    {
                        break;
                    }
                    tokenStart--;
                }
            }
            else
            {
                // Priority line: comma/semicolon-separated items
                int segStart = caretIndex;
                while (segStart > contentStart)
                {
                    char prev = text[segStart - 1];
                    if (prev == ',' || prev == ';' || prev == '\r' || prev == '\n')
                        break;
                    segStart--;
                }
                tokenStart = segStart;
                while (tokenStart < caretIndex && (text[tokenStart] == ' ' || text[tokenStart] == '\t'))
                    tokenStart++;
            }

            int tokenLength = caretIndex - tokenStart;
            string prefix = tokenLength > 0 ? text.Substring(tokenStart, tokenLength) : string.Empty;

            if (prefix.Length == 0 && !forceShowWhenEmpty)
                return query;

            // Detect whether caret is on a bare formula LHS (no '=' on the current line, and token is first on line)
            bool isFormulaLhsWithoutEquals = false;
            if (caretSection == AutocompleteSection.Formula)
            {
                bool hasEqualsOnLine = false;
                for (int p = contentStart; p < curLineContentEnd; p++)
                {
                    if (!inCommentChar[p] && (text[p] == '=' || text[p] == '＝'))
                    {
                        hasEqualsOnLine = true;
                        break;
                    }
                }

                if (!hasEqualsOnLine)
                {
                    int firstTokenPos = contentStart;
                    while (firstTokenPos < caretIndex && (text[firstTokenPos] == ' ' || text[firstTokenPos] == '\t'))
                        firstTokenPos++;

                    isFormulaLhsWithoutEquals = (tokenStart == firstTokenPos);
                }
            }

            List<AutocompleteCandidate> pool = new List<AutocompleteCandidate>();
            if (caretSection == AutocompleteSection.Anatomy)
            {
                foreach (string preset in AnatomyAutocompletePresets)
                {
                    pool.Add(CreatePlainCandidate(preset));
                }
            }
            else
            {
                HashSet<string> dedup = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                Action<AutocompleteCandidate> addCandidate = cand =>
                {
                    if (cand != null && !string.IsNullOrWhiteSpace(cand.DisplayText) && dedup.Add(cand.DisplayText))
                        pool.Add(cand);
                };
                Action<IEnumerable<string>> addAllPlain = items =>
                {
                    if (items == null) return;
                    foreach (string item in items)
                    {
                        if (!string.IsNullOrWhiteSpace(item) && dedup.Add(item))
                            pool.Add(CreatePlainCandidate(item));
                    }
                };

                addAllPlain(baseStructures);
                if (caretSection == AutocompleteSection.Formula)
                {
                    addAllPlain(priorFormulaLhs);
                    foreach (AutocompleteCandidate fnCand in FormulaFunctionSnippetCandidates)
                    {
                        addCandidate(fnCand);
                    }
                    if (isFormulaLhsWithoutEquals)
                    {
                        foreach (AutocompleteCandidate ptvCand in FormulaIterativePtvSnippetCandidates)
                        {
                            addCandidate(ptvCand);
                        }
                    }
                    foreach (string token in FormulaBuiltInAutocompleteTokens)
                    {
                        // On a bare LHS, show the 3 full PTV[i] = ... templates instead of bare "PTV[i]"
                        if (isFormulaLhsWithoutEquals && token.Equals("PTV[i]", StringComparison.OrdinalIgnoreCase))
                            continue;
                        addCandidate(CreatePlainCandidate(token));
                    }
                }
                else
                {
                    // [P1]-[P4] and [RP]: same Rx + StructureSet base structures + [Formula] LHS + applicable patient group shortcuts
                    addAllPlain(allFormulaLhs);
                    List<string> prioritySource = new List<string>();
                    if (baseStructures != null) prioritySource.AddRange(baseStructures);
                    prioritySource.AddRange(allFormulaLhs);
                    addAllPlain(BuildApplicablePriorityGroupShortcuts(prioritySource));
                }
            }

            List<AutocompleteCandidate> matches = pool
                .Where(item => string.IsNullOrEmpty(prefix) || item.DisplayText.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
                .OrderBy(item => item.SortKey, StringComparer.OrdinalIgnoreCase)
                .ToList();

            if (!forceShowWhenEmpty && matches.Count == 1 && matches[0].DisplayText.Equals(prefix, StringComparison.OrdinalIgnoreCase))
            {
                matches.Clear();
            }

            query.Section = caretSection;
            query.TokenStart = tokenStart;
            query.TokenLength = tokenLength;
            query.Prefix = prefix;
            query.Candidates = matches;
            return query;
        }

        private InputDialogResult ShowInputDialog(
            string rxName,
            string rxReferenceText,
            List<string> preCheckIssues,
            List<string> autocompleteBaseStructures,
            string savedLastInputForThisRx,
            Func<string, DryRunValidationResult> dryRunValidator)
        {
            Window win = new Window
            {
                Title = $"Rx2EthosAdaptive - Configure '{rxName}'",
                Width = 900,
                Height = 820,
                MinWidth = 720,
                MinHeight = 560,
                WindowStartupLocation = WindowStartupLocation.CenterScreen,
                ResizeMode = ResizeMode.CanResize
            };

            Grid root = new Grid { Margin = new Thickness(12) };
            root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto }); // Row 0: Collapsible Rx Pre-Check Banner
            root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(165), MinHeight = 75 }); // Row 1: Rx Reference
            root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(6) }); // Row 2: GridSplitter
            root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star), MinHeight = 180 }); // Row 3: Editor
            root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto }); // Row 4: Inline Validation Panel
            root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto }); // Row 5: Action Buttons

            // -----------------------------------------------------------------
            // Row 0: Collapsible Rx Pre-Check Banner (hidden when 0 issues)
            // -----------------------------------------------------------------
            if (preCheckIssues != null && preCheckIssues.Count > 0)
            {
                StringBuilder preSb = new StringBuilder();
                for (int i = 0; i < preCheckIssues.Count; i++)
                {
                    preSb.AppendLine($"{i + 1}. {preCheckIssues[i]}");
                }

                Border preBorder = new Border
                {
                    Background = new SolidColorBrush(Color.FromRgb(255, 248, 225)),
                    BorderBrush = new SolidColorBrush(Color.FromRgb(230, 162, 60)),
                    BorderThickness = new Thickness(1),
                    CornerRadius = new CornerRadius(3),
                    Padding = new Thickness(6, 4, 6, 4),
                    Margin = new Thickness(0, 0, 0, 8)
                };

                TextBox preTextBox = new TextBox
                {
                    Text = preSb.ToString().TrimEnd(),
                    IsReadOnly = true,
                    TextWrapping = TextWrapping.Wrap,
                    VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                    MaxHeight = 110,
                    Background = Brushes.Transparent,
                    BorderThickness = new Thickness(0),
                    FontFamily = new FontFamily("Consolas"),
                    FontSize = 11,
                    Margin = new Thickness(0, 4, 0, 0)
                };

                Expander preExpander = new Expander
                {
                    Header = $"⚠ Rx Pre-Check: {preCheckIssues.Count} issue(s) found — invalid items will be safely skipped if exported (click to collapse/expand)",
                    IsExpanded = true,
                    FontWeight = FontWeights.SemiBold,
                    Foreground = new SolidColorBrush(Color.FromRgb(140, 82, 0)),
                    Content = preTextBox
                };

                preBorder.Child = preExpander;
                Grid.SetRow(preBorder, 0);
                root.Children.Add(preBorder);
            }

            // -----------------------------------------------------------------
            // Row 1: Read-only Rx reference panel (resizable via GridSplitter)
            // -----------------------------------------------------------------
            GroupBox rxBox = new GroupBox
            {
                Header = "Draft Prescription Reference (Read-Only — drag bar below to resize)",
                Margin = new Thickness(0, 0, 0, 2)
            };
            TextBox rxInfoTextBox = new TextBox
            {
                Text = rxReferenceText,
                IsReadOnly = true,
                TextWrapping = TextWrapping.Wrap,
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                Background = Brushes.WhiteSmoke,
                FontFamily = new FontFamily("Consolas"),
                FontSize = 11,
                Padding = new Thickness(4)
            };
            rxBox.Content = rxInfoTextBox;
            Grid.SetRow(rxBox, 1);
            root.Children.Add(rxBox);

            // -----------------------------------------------------------------
            // Row 2: Draggable Horizontal GridSplitter
            // -----------------------------------------------------------------
            GridSplitter splitter = new GridSplitter
            {
                Height = 6,
                HorizontalAlignment = HorizontalAlignment.Stretch,
                VerticalAlignment = VerticalAlignment.Center,
                ResizeDirection = GridResizeDirection.Rows,
                ResizeBehavior = GridResizeBehavior.PreviousAndNext,
                Background = new SolidColorBrush(Color.FromRgb(220, 220, 220)),
                ToolTip = "Drag up or down to resize panels"
            };
            Grid.SetRow(splitter, 2);
            root.Children.Add(splitter);

            // -----------------------------------------------------------------
            // Row 3: Editable template notes ([Anatomy], [Formula], [P1]-[P4]/[RP]) with live autocomplete Popup
            // -----------------------------------------------------------------
            GroupBox inputBox = new GroupBox
            {
                Header = "Enter [Anatomy] (required), [Formula] (optional), and [P1]-[P4]/[RP] (optional) — autocomplete: Tab/Enter accept, Tab next field, Esc close, Ctrl+Space all",
                Margin = new Thickness(0, 2, 0, 6)
            };
            TextBox notesEditor = new TextBox
            {
                Text = GetDefaultNotesTemplate(),
                AcceptsReturn = true,
                AcceptsTab = true,
                TextWrapping = TextWrapping.NoWrap,
                HorizontalScrollBarVisibility = ScrollBarVisibility.Auto,
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                FontFamily = new FontFamily("Consolas"),
                FontSize = 12,
                Padding = new Thickness(6)
            };
            inputBox.Content = notesEditor;
            Grid.SetRow(inputBox, 3);
            root.Children.Add(inputBox);

            ListBox autocompleteListBox = new ListBox
            {
                MaxHeight = 210,
                MinWidth = 260,
                MaxWidth = 600,
                FontFamily = new FontFamily("Consolas"),
                FontSize = 12,
                Focusable = false,
                BorderThickness = new Thickness(1),
                BorderBrush = new SolidColorBrush(Color.FromRgb(120, 120, 120)),
                Background = Brushes.White
            };
            // Keep active highlight color crisp even while focus remains in notesEditor
            autocompleteListBox.Resources[SystemColors.InactiveSelectionHighlightBrushKey] = SystemColors.HighlightBrush;
            autocompleteListBox.Resources[SystemColors.InactiveSelectionHighlightTextBrushKey] = SystemColors.HighlightTextBrush;

            Popup autocompletePopup = new Popup
            {
                Child = autocompleteListBox,
                PlacementTarget = notesEditor,
                Placement = PlacementMode.Relative,
                StaysOpen = false,
                AllowsTransparency = false,
                Focusable = false
            };

            // -----------------------------------------------------------------
            // Row 4: Inline Collapsible Validation Feedback Panel (hidden by default)
            // -----------------------------------------------------------------
            Border valBorder = new Border
            {
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(3),
                Padding = new Thickness(6, 4, 6, 4),
                Margin = new Thickness(0, 0, 0, 8),
                Visibility = Visibility.Collapsed
            };

            TextBox valTextBox = new TextBox
            {
                IsReadOnly = true,
                TextWrapping = TextWrapping.Wrap,
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                MaxHeight = 135,
                Background = Brushes.Transparent,
                BorderThickness = new Thickness(0),
                FontFamily = new FontFamily("Consolas"),
                FontSize = 11,
                Margin = new Thickness(0, 4, 0, 0)
            };

            Expander valExpander = new Expander
            {
                IsExpanded = true,
                FontWeight = FontWeights.SemiBold,
                Content = valTextBox
            };
            valBorder.Child = valExpander;
            Grid.SetRow(valBorder, 4);
            root.Children.Add(valBorder);

            // -----------------------------------------------------------------
            // Row 5: Bottom Action Bar (Left: Help / Load Last Input; Right: Generate / Skip / Cancel)
            // -----------------------------------------------------------------
            DockPanel bottomBar = new DockPanel { LastChildFill = false };

            StackPanel leftBtns = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                HorizontalAlignment = HorizontalAlignment.Left
            };
            DockPanel.SetDock(leftBtns, Dock.Left);

            Button btnHelp = new Button
            {
                Content = "Help / Examples",
                Width = 125,
                Height = 30,
                ToolTip = "Open syntax guide & examples for [Anatomy], [P1]-[RP], and [Formula]"
            };
            leftBtns.Children.Add(btnHelp);

            Button btnLoadLast = null;
            if (!string.IsNullOrWhiteSpace(savedLastInputForThisRx))
            {
                btnLoadLast = new Button
                {
                    Content = "Load Last Input",
                    Width = 120,
                    Height = 30,
                    Margin = new Thickness(8, 0, 0, 0),
                    ToolTip = "Restore your last submitted input for this patient and prescription"
                };
                leftBtns.Children.Add(btnLoadLast);
            }
            bottomBar.Children.Add(leftBtns);

            StackPanel rightBtns = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                HorizontalAlignment = HorizontalAlignment.Right
            };
            DockPanel.SetDock(rightBtns, Dock.Right);

            Button btnSkipExport = new Button
            {
                Content = "Skip Invalid & Generate",
                Width = 165,
                Height = 30,
                Margin = new Thickness(0, 0, 8, 0),
                Visibility = Visibility.Collapsed,
                Background = new SolidColorBrush(Color.FromRgb(255, 243, 205)),
                ToolTip = "Skip the flagged invalid priority/formula lines and generate the remaining valid Ethos XML"
            };
            Button btnExport = new Button
            {
                Content = "Generate Ethos XML",
                Width = 150,
                Height = 30,
                Margin = new Thickness(0, 0, 8, 0)
            };
            Button btnCancel = new Button
            {
                Content = "Cancel",
                Width = 90,
                Height = 30,
                IsCancel = true
            };

            rightBtns.Children.Add(btnSkipExport);
            rightBtns.Children.Add(btnExport);
            rightBtns.Children.Add(btnCancel);
            bottomBar.Children.Add(rightBtns);

            Grid.SetRow(bottomBar, 5);
            root.Children.Add(bottomBar);

            // Track side-by-side Help window and last dry-run result
            Window helpWin = null;
            DryRunValidationResult lastDryRun = null;
            InputDialogResult finalOutcome = null;

            btnHelp.Click += (s, e) =>
            {
                if (helpWin != null && helpWin.IsLoaded)
                {
                    helpWin.Activate();
                    return;
                }
                helpWin = CreateHelpWindow(win);
                helpWin.Closed += (hs, he) => { helpWin = null; };
                helpWin.Show();
            };

            // Live cursor-aware autocomplete & snippet tab-stop state & handlers
            AutocompleteQuery activeAutocomplete = null;
            ActiveSnippetSession activeSnippet = null;
            bool suppressAutocomplete = false;
            bool isProgrammaticEdit = false;

            if (btnLoadLast != null)
            {
                btnLoadLast.Click += (s, e) =>
                {
                    suppressAutocomplete = true;
                    isProgrammaticEdit = true;
                    try
                    {
                        activeAutocomplete = null;
                        activeSnippet = null;
                        autocompletePopup.IsOpen = false;
                        notesEditor.SelectAll();
                        notesEditor.SelectedText = savedLastInputForThisRx;
                        notesEditor.Select(notesEditor.Text.Length, 0);
                    }
                    finally
                    {
                        isProgrammaticEdit = false;
                        suppressAutocomplete = false;
                    }
                    notesEditor.Focus();
                };
            }

            Action<bool> refreshAutocomplete = forceShow =>
            {
                if (suppressAutocomplete)
                    return;

                string editorText = notesEditor.Text ?? string.Empty;
                int caret = notesEditor.CaretIndex;
                AutocompleteQuery q = BuildAutocompleteQuery(editorText, caret, autocompleteBaseStructures, forceShow);

                // If user pressed Ctrl+Space while a snippet placeholder (e.g., "Structure") is highlighted,
                // replace the entire highlighted placeholder upon accepting a candidate.
                if (forceShow && activeSnippet != null && notesEditor.SelectionLength > 0 &&
                    notesEditor.SelectionStart == q.TokenStart && q.TokenLength == 0 &&
                    activeSnippet.IsExactFieldSelection(notesEditor.SelectionStart, notesEditor.SelectionLength))
                {
                    q.TokenLength = notesEditor.SelectionLength;
                }

                if (q.Section == AutocompleteSection.None || q.Candidates.Count == 0)
                {
                    activeAutocomplete = null;
                    autocompletePopup.IsOpen = false;
                    return;
                }

                activeAutocomplete = q;
                autocompleteListBox.ItemsSource = q.Candidates;
                autocompleteListBox.SelectedIndex = 0;
                autocompleteListBox.ScrollIntoView(q.Candidates[0]);

                Rect caretRect = notesEditor.GetRectFromCharacterIndex(caret, false);
                if (!double.IsNaN(caretRect.Left) && !double.IsInfinity(caretRect.Left))
                {
                    autocompletePopup.HorizontalOffset = Math.Max(0, caretRect.Left);
                    autocompletePopup.VerticalOffset = Math.Max(0, caretRect.Bottom + 2);
                }

                autocompletePopup.IsOpen = true;
            };

            Action<AutocompleteCandidate> acceptAutocompleteItem = chosen =>
            {
                if (activeAutocomplete == null || chosen == null || string.IsNullOrEmpty(chosen.InsertText))
                    return;

                string current = notesEditor.Text ?? string.Empty;
                int start = Math.Max(0, Math.Min(activeAutocomplete.TokenStart, current.Length));
                int len = Math.Max(0, Math.Min(activeAutocomplete.TokenLength, current.Length - start));

                suppressAutocomplete = true;
                isProgrammaticEdit = true;
                try
                {
                    notesEditor.Select(start, len);
                    notesEditor.SelectedText = chosen.InsertText;

                    if (chosen.HasTabStops)
                    {
                        activeSnippet = ActiveSnippetSession.Create(start, chosen);
                        SnippetField first = activeSnippet.Fields[0];
                        notesEditor.Select(first.Start, first.Length);
                    }
                    else
                    {
                        if (activeSnippet != null && !activeSnippet.ApplyEdit(start, len, chosen.InsertText.Length))
                        {
                            activeSnippet = null;
                        }
                        notesEditor.Select(start + chosen.InsertText.Length, 0);
                    }
                }
                finally
                {
                    isProgrammaticEdit = false;
                    suppressAutocomplete = false;
                }

                activeAutocomplete = null;
                autocompletePopup.IsOpen = false;
                notesEditor.Focus();
            };

            notesEditor.PreviewKeyDown += (s, e) =>
            {
                if (e.Key == Key.Space && (Keyboard.Modifiers & ModifierKeys.Control) == ModifierKeys.Control)
                {
                    refreshAutocomplete(true);
                    e.Handled = true;
                    return;
                }

                if (autocompletePopup.IsOpen && autocompleteListBox.Items.Count > 0)
                {
                    if (e.Key == Key.Down)
                    {
                        int next = (autocompleteListBox.SelectedIndex + 1) % autocompleteListBox.Items.Count;
                        autocompleteListBox.SelectedIndex = next;
                        autocompleteListBox.ScrollIntoView(autocompleteListBox.SelectedItem);
                        e.Handled = true;
                    }
                    else if (e.Key == Key.Up)
                    {
                        int prev = (autocompleteListBox.SelectedIndex - 1 + autocompleteListBox.Items.Count) % autocompleteListBox.Items.Count;
                        autocompleteListBox.SelectedIndex = prev;
                        autocompleteListBox.ScrollIntoView(autocompleteListBox.SelectedItem);
                        e.Handled = true;
                    }
                    else if (e.Key == Key.Tab || e.Key == Key.Enter)
                    {
                        AutocompleteCandidate chosen = autocompleteListBox.SelectedItem as AutocompleteCandidate;
                        if (chosen != null)
                        {
                            acceptAutocompleteItem(chosen);
                            e.Handled = true;
                        }
                    }
                    else if (e.Key == Key.Escape)
                    {
                        activeAutocomplete = null;
                        autocompletePopup.IsOpen = false;
                        e.Handled = true;
                    }
                    return;
                }

                // Snippet tab-stop navigation when autocomplete popup is closed
                if (activeSnippet != null)
                {
                    int textLen = (notesEditor.Text ?? string.Empty).Length;
                    int selStart = notesEditor.SelectionStart;
                    int selEnd = selStart + notesEditor.SelectionLength;

                    if (e.Key == Key.Tab)
                    {
                        bool shift = (Keyboard.Modifiers & ModifierKeys.Shift) == ModifierKeys.Shift;
                        int containingIdx = activeSnippet.FindContainingFieldIndex(selStart, selEnd);
                        int targetIdx;

                        if (shift)
                        {
                            if (containingIdx >= 0)
                            {
                                targetIdx = Math.Max(0, containingIdx - 1);
                            }
                            else
                            {
                                targetIdx = 0;
                                for (int i = activeSnippet.Fields.Count - 1; i >= 0; i--)
                                {
                                    if (activeSnippet.Fields[i].End <= selStart)
                                    {
                                        targetIdx = i;
                                        break;
                                    }
                                }
                            }
                        }
                        else
                        {
                            if (containingIdx >= 0)
                            {
                                targetIdx = containingIdx + 1;
                            }
                            else
                            {
                                targetIdx = activeSnippet.Fields.Count;
                                for (int i = 0; i < activeSnippet.Fields.Count; i++)
                                {
                                    if (activeSnippet.Fields[i].Start >= selEnd)
                                    {
                                        targetIdx = i;
                                        break;
                                    }
                                }
                            }
                        }

                        isProgrammaticEdit = true;
                        try
                        {
                            if (targetIdx >= 0 && targetIdx < activeSnippet.Fields.Count)
                            {
                                SnippetField f = activeSnippet.Fields[targetIdx];
                                int clampedStart = Math.Max(0, Math.Min(f.Start, textLen));
                                int clampedLen = Math.Max(0, Math.Min(f.Length, textLen - clampedStart));
                                activeSnippet.CurrentFieldIndex = targetIdx;
                                notesEditor.Select(clampedStart, clampedLen);
                            }
                            else
                            {
                                int exitPos = Math.Max(0, Math.Min(activeSnippet.RangeEnd, textLen));
                                activeSnippet = null;
                                notesEditor.Select(exitPos, 0);
                            }
                        }
                        finally
                        {
                            isProgrammaticEdit = false;
                        }
                        e.Handled = true;
                    }
                    else if (e.Key == Key.Enter)
                    {
                        // Exit single-line formula snippet cleanly at end of formula instead of splitting it across lines
                        int exitPos = Math.Max(0, Math.Min(activeSnippet.RangeEnd, textLen));
                        isProgrammaticEdit = true;
                        try
                        {
                            activeSnippet = null;
                            notesEditor.Select(exitPos, 0);
                        }
                        finally
                        {
                            isProgrammaticEdit = false;
                        }
                        e.Handled = true;
                    }
                    else if (e.Key == Key.Escape)
                    {
                        activeSnippet = null;
                        notesEditor.Select(selEnd, 0);
                        e.Handled = true;
                    }
                }
            };

            autocompleteListBox.PreviewMouseLeftButtonDown += (s, e) =>
            {
                DependencyObject dep = e.OriginalSource as DependencyObject;
                while (dep != null && !(dep is ListBoxItem))
                {
                    dep = VisualTreeHelper.GetParent(dep);
                }

                ListBoxItem lbi = dep as ListBoxItem;
                if (lbi != null)
                {
                    AutocompleteCandidate chosen = lbi.DataContext as AutocompleteCandidate ?? lbi.Content as AutocompleteCandidate;
                    if (chosen != null)
                    {
                        acceptAutocompleteItem(chosen);
                        e.Handled = true;
                    }
                }
            };

            notesEditor.PreviewMouseLeftButtonDown += (s, e) =>
            {
                if (autocompletePopup.IsOpen)
                {
                    activeAutocomplete = null;
                    autocompletePopup.IsOpen = false;
                }
            };

            notesEditor.SelectionChanged += (s, e) =>
            {
                if (isProgrammaticEdit || activeSnippet == null)
                    return;

                int selStart = notesEditor.SelectionStart;
                int selEnd = selStart + notesEditor.SelectionLength;
                if (selStart < activeSnippet.RangeStart || selEnd > activeSnippet.RangeEnd)
                {
                    activeSnippet = null;
                }
            };

            win.LocationChanged += (s, e) => { autocompletePopup.IsOpen = false; };
            win.SizeChanged += (s, e) => { autocompletePopup.IsOpen = false; };
            win.Deactivated += (s, e) => { autocompletePopup.IsOpen = false; };

            // Reset validation button state, update snippet spans, and refresh autocomplete whenever user edits text
            notesEditor.TextChanged += (s, e) =>
            {
                lastDryRun = null;
                if (btnSkipExport.Visibility == Visibility.Visible)
                {
                    btnSkipExport.Visibility = Visibility.Collapsed;
                }
                if (btnExport.Visibility != Visibility.Visible)
                {
                    btnExport.Visibility = Visibility.Visible;
                }
                if (!btnExport.IsEnabled)
                {
                    btnExport.IsEnabled = true;
                }

                if (!isProgrammaticEdit && activeSnippet != null)
                {
                    if (e.UndoAction == UndoAction.Undo || e.UndoAction == UndoAction.Redo)
                    {
                        activeSnippet = null;
                    }
                    else
                    {
                        foreach (TextChange change in e.Changes)
                        {
                            if (!activeSnippet.ApplyEdit(change.Offset, change.RemovedLength, change.AddedLength))
                            {
                                activeSnippet = null;
                                break;
                            }
                        }
                    }
                }

                refreshAutocomplete(false);
            };

            Action<DryRunValidationResult> displayValidationResult = res =>
            {
                if (res.FatalErrors.Count > 0)
                {
                    StringBuilder sb = new StringBuilder();
                    int idx = 1;
                    foreach (string fe in res.FatalErrors)
                        sb.AppendLine($"{idx++}. [Required] {fe}");
                    foreach (string sw in res.SkippableWarnings)
                        sb.AppendLine($"{idx++}. [Warning] {sw}");

                    valBorder.Background = new SolidColorBrush(Color.FromRgb(253, 236, 234));
                    valBorder.BorderBrush = new SolidColorBrush(Color.FromRgb(217, 48, 37));
                    valExpander.Foreground = new SolidColorBrush(Color.FromRgb(165, 14, 14));
                    valExpander.Header = $"✖ Cannot Export: {res.FatalErrors.Count} required issue(s) must be fixed" +
                        (res.SkippableWarnings.Count > 0 ? $" (+ {res.SkippableWarnings.Count} warning(s))" : string.Empty);
                    valTextBox.Text = sb.ToString().TrimEnd();
                    valTextBox.Visibility = Visibility.Visible;
                    valExpander.IsExpanded = true;
                    valBorder.Visibility = Visibility.Visible;
                    btnSkipExport.Visibility = Visibility.Collapsed;
                    btnExport.Visibility = Visibility.Visible;
                    btnExport.IsEnabled = false;
                }
                else if (res.SkippableWarnings.Count > 0)
                {
                    StringBuilder sb = new StringBuilder();
                    for (int i = 0; i < res.SkippableWarnings.Count; i++)
                        sb.AppendLine($"{i + 1}. {res.SkippableWarnings[i]}");

                    valBorder.Background = new SolidColorBrush(Color.FromRgb(255, 248, 225));
                    valBorder.BorderBrush = new SolidColorBrush(Color.FromRgb(230, 162, 60));
                    valExpander.Foreground = new SolidColorBrush(Color.FromRgb(140, 82, 0));
                    valExpander.Header = $"⚠ Validation found {res.SkippableWarnings.Count} issue(s) — fix above and click 'Generate Ethos XML', or click 'Skip Invalid & Generate'";
                    valTextBox.Text = sb.ToString().TrimEnd();
                    valTextBox.Visibility = Visibility.Visible;
                    valExpander.IsExpanded = true;
                    valBorder.Visibility = Visibility.Visible;
                    btnExport.Visibility = Visibility.Collapsed;
                    btnSkipExport.Visibility = Visibility.Visible;
                }
                else
                {
                    valBorder.Visibility = Visibility.Collapsed;
                    btnSkipExport.Visibility = Visibility.Collapsed;
                    btnExport.Visibility = Visibility.Visible;
                    btnExport.IsEnabled = true;
                }
            };

            btnExport.Click += (s, e) =>
            {
                string currentText = notesEditor.Text ?? string.Empty;
                lastDryRun = dryRunValidator(currentText);

                if (lastDryRun.FatalErrors.Count > 0 || lastDryRun.SkippableWarnings.Count > 0)
                {
                    displayValidationResult(lastDryRun);
                    return;
                }

                finalOutcome = new InputDialogResult
                {
                    FilteredNotes = lastDryRun.FilteredNotes,
                    SkippableWarnings = new List<string>(),
                    RawNotesText = currentText
                };
                win.DialogResult = true;
                win.Close();
            };

            btnSkipExport.Click += (s, e) =>
            {
                string currentText = notesEditor.Text ?? string.Empty;
                DryRunValidationResult res = lastDryRun ?? dryRunValidator(currentText);
                if (res.FatalErrors.Count > 0)
                {
                    displayValidationResult(res);
                    return;
                }

                finalOutcome = new InputDialogResult
                {
                    FilteredNotes = res.FilteredNotes,
                    SkippableWarnings = new List<string>(res.SkippableWarnings),
                    RawNotesText = currentText
                };
                win.DialogResult = true;
                win.Close();
            };

            win.Content = root;
            bool? dialogResult = win.ShowDialog();
            return dialogResult == true ? finalOutcome : null;
        }

        private Window CreateHelpWindow(Window owner)
        {
            Window helpWin = new Window
            {
                Title = "Rx2EthosAdaptive - Quick Reference & Examples",
                Width = 780,
                Height = 640,
                Owner = owner,
                WindowStartupLocation = WindowStartupLocation.CenterOwner,
                ResizeMode = ResizeMode.CanResize
            };

            Grid grid = new Grid { Margin = new Thickness(12) };
            grid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
            grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

            TextBox helpBox = new TextBox
            {
                Text = GetHelpReferenceText(),
                IsReadOnly = true,
                TextWrapping = TextWrapping.Wrap,
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                HorizontalScrollBarVisibility = ScrollBarVisibility.Auto,
                Background = Brushes.WhiteSmoke,
                FontFamily = new FontFamily("Consolas"),
                FontSize = 12,
                Padding = new Thickness(8),
                Margin = new Thickness(0, 0, 0, 10)
            };
            Grid.SetRow(helpBox, 0);
            grid.Children.Add(helpBox);

            Button btnClose = new Button
            {
                Content = "Close",
                Width = 100,
                Height = 28,
                HorizontalAlignment = HorizontalAlignment.Right,
                IsCancel = true,
                IsDefault = true
            };
            btnClose.Click += (s, e) => helpWin.Close();
            Grid.SetRow(btnClose, 1);
            grid.Children.Add(btnClose);

            helpWin.Content = grid;
            return helpWin;
        }

        private string GetHelpReferenceText()
        {
            return
@"=== 1. [Anatomy] (REQUIRED — exactly 1 line: Region, Site, Laterality) ===
Laterality options: Left | Right | Bilateral | None (default if omitted: None)
Tip: Start typing after [Anatomy] to filter the 30-item alphabetical dropdown (Tab/Enter to accept, Esc to close, Ctrl+Space to open all).

Supported Ethos Region / Site combinations (alphabetical):
  Abdomen, Adrenal Gland, Left
  Abdomen, Adrenal Gland, Right
  Abdomen, Kidney, Left
  Abdomen, Kidney, Right
  Abdomen, Liver, None
  Abdomen, Lower esophagus, Left
  Abdomen, Other Abdomen, None
  Abdomen, Pancreas, None
  Abdomen, Paraaortic, Left
  Abdomen, Stomach, Left
  Head and Neck, Hypopharynx, None
  Head and Neck, Larynx, None
  Head and Neck, Nasopharynx, None
  Head and Neck, Oropharynx, None
  Head and Neck, Other Head and Neck, Bilateral
  Pelvis, Anus, None
  Pelvis, Bladder, None
  Pelvis, Cervix, None
  Pelvis, Other Pelvis, None
  Pelvis, Prostate, None
  Pelvis, Rectum, None
  Pelvis, Uterus, None
  Thorax, Breast, Left
  Thorax, Breast, Right
  Thorax, Esophagus, None
  Thorax, Lung, Left
  Thorax, Lung, Right
  Thorax, Mediastinum, None
  Thorax, Other Thorax, None
  Thorax, Ribs, None

Example:
  [Anatomy] Abdomen, Liver, None


=== 2. [Formula] (OPTIONAL) ===
Tip: Start typing a structure name to open autocomplete suggestions from Rx (catalog XML names), active StructureSet, prior formula LHS, and built-in macros (Tab/Enter to accept).

Key rules:
- Margin units: INTEGER mm only (e.g., 3 mm, -5 mm) OR max 1 decimal place in cm (e.g., 0.3 cm -> 3 mm).
  (3.5 mm and 0.35 cm are rejected because Ethos only supports whole-mm margins.)
- Subtraction: ALWAYS put spaces on BOTH sides of '-' (e.g., Liver - GTVs).
- RHS Targets (GTV*/PTV*/ITV*/CTV*) must exist in Eclipse StructureSet, Rx, or an earlier formula LHS.
- Regular formulas do NOT auto-crop to BODY (add '& BODY' if desired). ContourRing auto-crops to BODY.
- Auto-generated automatically (no formula needed unless overriding):
    ContourRing (all PTVs: 3cm Lat / 3cm AP / 2cm SI & BODY, with Report-Only Dmax)
    Liver-GTVs / LiverEff  (Liver - GTVs - CTVs - ITVs)
    Lungs-GTVs / LungsEff  (Union(Lung_L, Lung_R) - GTVs - CTVs - ITVs)
    CHBT / CentralHepatoBiliaryTract  (Portal_Vein + 1.5 cm)

Supported syntax & examples:
  Symmetric margin [pos/zero/neg]:
    BowelPRV = Bowel + 3 mm
    PTV_in = PTV5000 - 2 mm
    SpinalCord+5mm = SpinalCord + 5 mm

  Anisotropic 6-sided margin [strictly positive]:
    AsymMargin(Bowel, L=2mm, R=3mm, A=1mm, P=2mm, S=1mm, I=2mm)

  Axis-symmetric margin [strictly positive]:
    AxisSymMargin(PTV, Lat=3cm, AP=3cm, SI=2cm)

  Ring / Wall [pos/zero/neg, inner < outer]:
    Ring2cm = Ring(PTV5000, -5mm, 8mm)

  Boolean Union (+), Subtraction ( - ), Intersection (&&):
    Liver-GTVs = Liver - GTVs
    PTV5000_Pancrs = (GTV5000_Pancrs + 0.4 cm) - (BowelPRV + StomachPRV)
    PTV3000_Pancrs = (GTV5000_Pancrs + 0.4 cm) - PTV5000_Pancrs
    PTV3000_Pancrs = (GTV5000_Pancrs + 0.4 cm) && (BowelPRV + StomachPRV)

  Iterative all-target pairs (expands to every matching suffix in Rx/StructureSet):
    PTV[i] = GTV[i] + 3mm
    PTV[i] = CTV[i] + 0.5 cm


=== 3. Priorities: [P1], [P2], [P3], [P4], [RP] (OPTIONAL) ===
- Unlisted Targets default to Priority 2; unlisted OARs/PRVs default to Priority 4.
- [P1]-[P4] structures must exist in Rx (typos are flagged before export).
- [RP] = Report Only (no priority; accepts any valid structure in active StructureSet, Rx, or [Formula]).
- Separate items with commas or semicolons. Empty tags may be left blank or deleted.

Recommended Paired Organ Names:
  Kidney: Kidney_L, Kidney_R, Kidney_each, Both Kidneys
  Lung:   Lung_L, Lung_R, Lung_each, Both Lungs

Group shortcuts:
  Targets | PTVs | GTVs | CTVs | ITVs
  Combined paired organs (matches composite organ ONLY):
    Kidneys | Lungs | Parotids | Breasts | Femurs | Hippocampi | Cochleas
  Individual paired organs (matches Left & Right ONLY; exports *_L and *_R):
    Kidney_each | Lung_each | Parotid_each | Breast_each | Femur_each | Hippocampus_each | Cochlea_each

Example:
  [P1] Bowel, BowelPRV, Stomach, StomachPRV, Duodenum, DuodenumPRV, Spinal Canal
  [P2]
  [P3] Aorta, Chestwall, Kidneys, Kidney_each, Liver-GTVs
  [P4]
  [RP] Heart";
        }

        private void ShowExportSummaryDialog(int exportedCount, List<string> savedFiles, List<string> allMessages, string rawInputText)
        {
            StringBuilder summary = new StringBuilder();
            if (exportedCount > 0)
            {
                summary.AppendLine($"Successfully exported {exportedCount} Draft prescription to Ethos XML:");
                foreach (string path in savedFiles)
                {
                    summary.AppendLine($"  - {path}");
                }
            }
            else
            {
                summary.AppendLine("No Ethos XML files were exported.");
            }

            if (allMessages.Count > 0)
            {
                summary.AppendLine();
                summary.AppendLine("Warnings / skipped items below (review & adjust in Ethos if needed):");
                for (int i = 0; i < allMessages.Count; i++)
                {
                    summary.AppendLine($"{i + 1}. {allMessages[i]}");
                }
            }

            string fullText = summary.ToString().TrimEnd();

            Window win = new Window
            {
                Title = "Rx2EthosAdaptive - Export Summary",
                Width = 760,
                Height = allMessages.Count > 0 ? 480 : 240,
                WindowStartupLocation = WindowStartupLocation.CenterScreen,
                ResizeMode = ResizeMode.CanResize
            };

            Grid grid = new Grid { Margin = new Thickness(12) };
            grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            grid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
            grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

            string statusTitle = exportedCount > 0
                ? (allMessages.Count > 0
                    ? $"Export completed with {allMessages.Count} warning(s) / skipped item(s)."
                    : "Export completed cleanly with no warnings.")
                : "Export canceled — no XML file was saved.";

            TextBlock header = new TextBlock
            {
                Text = statusTitle,
                FontWeight = FontWeights.SemiBold,
                FontSize = 13,
                Foreground = exportedCount > 0
                    ? (allMessages.Count > 0 ? new SolidColorBrush(Color.FromRgb(140, 82, 0)) : new SolidColorBrush(Color.FromRgb(27, 94, 32)))
                    : Brushes.DimGray,
                Margin = new Thickness(0, 0, 0, 8)
            };
            Grid.SetRow(header, 0);
            grid.Children.Add(header);

            TextBox summaryBox = new TextBox
            {
                Text = fullText,
                IsReadOnly = true,
                TextWrapping = TextWrapping.Wrap,
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                HorizontalScrollBarVisibility = ScrollBarVisibility.Auto,
                Background = Brushes.WhiteSmoke,
                FontFamily = new FontFamily("Consolas"),
                FontSize = 12,
                Padding = new Thickness(8),
                Margin = new Thickness(0, 0, 0, 10)
            };
            Grid.SetRow(summaryBox, 1);
            grid.Children.Add(summaryBox);

            StackPanel btnPanel = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                HorizontalAlignment = HorizontalAlignment.Right
            };
            Button btnCopyInput = null;
            if (!string.IsNullOrWhiteSpace(rawInputText))
            {
                btnCopyInput = new Button
                {
                    Content = "Copy Input",
                    Width = 110,
                    Height = 30,
                    Margin = new Thickness(0, 0, 8, 0),
                    ToolTip = "Copy your submitted [Anatomy], [Formula], and [P1]-[RP] text to the clipboard"
                };
                btnCopyInput.Click += (s, e) =>
                {
                    try
                    {
                        Clipboard.SetText(rawInputText);
                        btnCopyInput.Content = "Input Copied!";
                    }
                    catch
                    {
                        // Ignore clipboard lock errors on Citrix/RDS
                    }
                };
                btnPanel.Children.Add(btnCopyInput);
            }
            Button btnCopy = new Button
            {
                Content = "Copy Summary",
                Width = 120,
                Height = 30,
                Margin = new Thickness(0, 0, 8, 0)
            };
            Button btnClose = new Button
            {
                Content = "OK",
                Width = 90,
                Height = 30,
                IsDefault = true,
                IsCancel = true
            };

            btnCopy.Click += (s, e) =>
            {
                try
                {
                    Clipboard.SetText(fullText);
                    btnCopy.Content = "Copied!";
                }
                catch
                {
                    // Ignore clipboard lock errors on Citrix/RDS
                }
            };
            btnClose.Click += (s, e) => win.Close();

            btnPanel.Children.Add(btnCopy);
            btnPanel.Children.Add(btnClose);
            Grid.SetRow(btnPanel, 2);
            grid.Children.Add(btnPanel);

            win.Content = grid;
            win.ShowDialog();
        }

        private string GetDefaultNotesTemplate()
        {
            return
@"<!-- Type after [Anatomy] to filter suggestions (Tab/Enter to accept, Esc to close, Ctrl+Space for full list) -->
[Anatomy] 

<!-- Structure formulas. Example: BowelPRV = Bowel + 3 mm
PTV5500_Liver = PTV5000_Liver - 1 cm
PTV5000_Pancrs = (GTV5000_Pancrs + 0.4 cm) - (BowelPRV + StomachPRV) -->
[Formula]


<!-- Priorities of Targets and OARs. Unlisted Targets default to Priority 2; unlisted OARs default to Priority 4.
Example: [P1] Bowel, BowelPRV, Stomach, StomachPRV, Duodenum, DuodenumPRV, Spinal Canal -->
[P1] 
[P2] 
[P3] 
[P4] 
[RP] ";
        }

        #endregion

        #region 3. Tag Validation & User Notes Parser

        private class FormulaDefinition
        {
            public string RawLine;
            public string TargetName;
            public string ExpressionText;
        }

        private class ParsedUserNotes
        {
            public int AnatomyTagCount = 0;
            public int AnatomyEntryCount = 0;
            public bool IsAnatomyValid = false;
            public string AnatomicalRegion = "";
            public string AnatomicalSite = "";
            public string Laterality = "None";
            public Dictionary<int, List<string>> PriorityRules = new Dictionary<int, List<string>>
            {
                { 1, new List<string>() },
                { 2, new List<string>() },
                { 3, new List<string>() },
                { 4, new List<string>() }
            };
            public List<string> ReportOnlyRules = new List<string>();
            public List<FormulaDefinition> Formulas = new List<FormulaDefinition>();
        }

        private bool HasAnatomyTag(string rawNotes)
        {
            string stripped = StripHtmlComments(rawNotes ?? string.Empty);
            return stripped.IndexOf("[Anatomy]", StringComparison.OrdinalIgnoreCase) >= 0;
        }

        private string StripHtmlComments(string input)
        {
            if (string.IsNullOrEmpty(input))
                return string.Empty;
            return Regex.Replace(input, @"<!--.*?-->", string.Empty, RegexOptions.Singleline);
        }

        private ParsedUserNotes ParseUserNotes(string rawNotes, List<string> messages)
        {
            ParsedUserNotes parsed = new ParsedUserNotes();
            string cleaned = StripHtmlComments(rawNotes ?? string.Empty);

            string currentSection = "";
            string[] lines = cleaned.Split(new[] { "\r\n", "\n", "\r" }, StringSplitOptions.None);

            foreach (string rawLine in lines)
            {
                string line = rawLine.Trim();
                if (string.IsNullOrWhiteSpace(line))
                    continue;

                Match tagMatch = Regex.Match(line, @"^\[(Anatomy|P1|P2|P3|P4|RP|Formula)\]\s*(.*)$", RegexOptions.IgnoreCase);
                if (tagMatch.Success)
                {
                    currentSection = tagMatch.Groups[1].Value.ToUpperInvariant();
                    if (currentSection == "ANATOMY")
                    {
                        parsed.AnatomyTagCount++;
                    }

                    string inlineContent = tagMatch.Groups[2].Value.Trim();
                    if (!string.IsNullOrWhiteSpace(inlineContent))
                    {
                        ProcessSectionLine(currentSection, inlineContent, parsed, messages);
                    }
                    continue;
                }

                if (!string.IsNullOrEmpty(currentSection))
                {
                    ProcessSectionLine(currentSection, line, parsed, messages);
                }
            }

            return parsed;
        }

        private void ProcessSectionLine(string section, string content, ParsedUserNotes parsed, List<string> messages)
        {
            if (section == "ANATOMY")
            {
                parsed.AnatomyEntryCount++;
                if (parsed.AnatomyEntryCount > 1)
                {
                    parsed.IsAnatomyValid = false;
                    return;
                }

                string norm = content.Replace('，', ',');
                string[] parts = norm.Split(new[] { ',' }, StringSplitOptions.RemoveEmptyEntries);
                if (parts.Length >= 2 && parts.Length <= 3)
                {
                    string region = parts[0].Trim();
                    string site = parts[1].Trim();
                    string rawLat = parts.Length == 3 ? parts[2].Trim() : "None";
                    string canonicalLat;

                    if (!string.IsNullOrWhiteSpace(region) &&
                        !string.IsNullOrWhiteSpace(site) &&
                        TryNormalizeLaterality(rawLat, out canonicalLat))
                    {
                        parsed.AnatomicalRegion = region;
                        parsed.AnatomicalSite = site;
                        parsed.Laterality = canonicalLat;
                        parsed.IsAnatomyValid = true;
                    }
                    else
                    {
                        parsed.IsAnatomyValid = false;
                    }
                }
                else
                {
                    parsed.IsAnatomyValid = false;
                }
            }
            else if (section == "P1" || section == "P2" || section == "P3" || section == "P4")
            {
                int level = int.Parse(section.Substring(1), CultureInfo.InvariantCulture);
                string norm = content.Replace('，', ',');
                foreach (string item in norm.Split(new[] { ',', ';' }, StringSplitOptions.RemoveEmptyEntries))
                {
                    string trimmed = item.Trim();
                    if (!string.IsNullOrWhiteSpace(trimmed))
                    {
                        parsed.PriorityRules[level].Add(trimmed);
                    }
                }
            }
            else if (section == "RP")
            {
                string norm = content.Replace('，', ',');
                foreach (string item in norm.Split(new[] { ',', ';' }, StringSplitOptions.RemoveEmptyEntries))
                {
                    string trimmed = item.Trim();
                    if (!string.IsNullOrWhiteSpace(trimmed))
                    {
                        parsed.ReportOnlyRules.Add(trimmed);
                    }
                }
            }
            else if (section == "FORMULA")
            {
                string norm = NormalizeFullWidthChars(content);
                int eqIdx = norm.IndexOf('=');
                if (eqIdx <= 0 || eqIdx >= norm.Length - 1)
                {
                    messages.Add($"[Formula] -> Unrecognized syntax (skipped): {content}");
                    return;
                }

                string lhs = NormalizeStructureName(norm.Substring(0, eqIdx));
                string rhs = norm.Substring(eqIdx + 1).Trim();
                if (string.IsNullOrWhiteSpace(lhs) || string.IsNullOrWhiteSpace(rhs))
                {
                    messages.Add($"[Formula] -> Unrecognized syntax (skipped): {content}");
                    return;
                }

                parsed.Formulas.Add(new FormulaDefinition
                {
                    RawLine = content,
                    TargetName = lhs,
                    ExpressionText = rhs
                });
            }
        }

        private static bool TryNormalizeLaterality(string raw, out string canonical)
        {
            canonical = "None";
            if (string.IsNullOrWhiteSpace(raw))
                return true;

            string trimmed = raw.Trim();
            if (trimmed.Equals("Left", StringComparison.OrdinalIgnoreCase)) { canonical = "Left"; return true; }
            if (trimmed.Equals("Right", StringComparison.OrdinalIgnoreCase)) { canonical = "Right"; return true; }
            if (trimmed.Equals("Bilateral", StringComparison.OrdinalIgnoreCase)) { canonical = "Bilateral"; return true; }
            if (trimmed.Equals("None", StringComparison.OrdinalIgnoreCase)) { canonical = "None"; return true; }
            return false;
        }

        // Full in-memory Dry-Run validation & safe filtering:
        //   - FatalErrors (hard-block): Only [Anatomy] missing / multiple / invalid format.
        //   - SkippableWarnings (can fix inline OR click 'Skip Invalid & Generate'):
        //       1. [P1]-[P4] items not listed in Rx; [RP] items not found in active StructureSet, Rx, or [Formula].
        //       2. Malformed [Formula] syntax, hyphen spacing, margin precision (integer mm / max 1-dec cm),
        //          unknown RHS targets/structures, unmatched iterative PTV[i] formulas.
        //       3. Full Dry-Run parse of every surviving formula through FormulaParser,
        //          TryNormalizeIntersectionForEthos, ValidateEthosArithmeticTree, and IsBuiltInEthosDerivedOar
        //          so 100% of formula errors are surfaced before saving XML.
        //   - FilteredNotes contains ONLY valid priority rules & valid formulas so 'Skip Invalid & Generate'
        //     always produces a 100% Ethos-importable XML without leaking typo structures.
        private DryRunValidationResult RunFullInputDryRun(
            string rawNotesText,
            RTPrescription rx,
            int rxFractions,
            StructureSet activeStructureSet,
            RxValidationContext rxCtx)
        {
            DryRunValidationResult result = new DryRunValidationResult();
            List<string> syntaxMsgs = new List<string>();
            ParsedUserNotes rawNotes = ParseUserNotes(rawNotesText ?? string.Empty, syntaxMsgs);

            // 1. Fatal [Anatomy] validation
            if (!HasAnatomyTag(rawNotesText))
            {
                result.FatalErrors.Add("Missing required tag [Anatomy]. Format: [Anatomy] Region, Site, Laterality (e.g., [Anatomy] Abdomen, Liver, None).");
            }
            else if (rawNotes.AnatomyTagCount > 1 || rawNotes.AnatomyEntryCount > 1)
            {
                result.FatalErrors.Add("Multiple [Anatomy] entries detected. Keep exactly one [Anatomy] line.");
            }
            else if (rawNotes.AnatomyEntryCount == 0 ||
                     !rawNotes.IsAnatomyValid ||
                     string.IsNullOrWhiteSpace(rawNotes.AnatomicalRegion) ||
                     string.IsNullOrWhiteSpace(rawNotes.AnatomicalSite))
            {
                result.FatalErrors.Add("Invalid or empty [Anatomy] entry. Expected: [Anatomy] Region, Site, Laterality (Left / Right / Bilateral / None).");
            }

            foreach (string sm in syntaxMsgs)
            {
                if (!string.IsNullOrWhiteSpace(sm) && !result.SkippableWarnings.Contains(sm))
                    result.SkippableWarnings.Add(sm);
            }

            // Build clean filtered copy
            ParsedUserNotes filtered = new ParsedUserNotes
            {
                AnatomyTagCount = rawNotes.AnatomyTagCount,
                AnatomyEntryCount = rawNotes.AnatomyEntryCount,
                IsAnatomyValid = rawNotes.IsAnatomyValid,
                AnatomicalRegion = rawNotes.AnatomicalRegion,
                AnatomicalSite = rawNotes.AnatomicalSite,
                Laterality = rawNotes.Laterality
            };

            if (rxCtx == null)
            {
                filtered.ReportOnlyRules.AddRange(rawNotes.ReportOnlyRules);
                for (int lv = 1; lv <= 4; lv++)
                    filtered.PriorityRules[lv].AddRange(rawNotes.PriorityRules[lv]);
                filtered.Formulas.AddRange(rawNotes.Formulas);
                result.FilteredNotes = filtered;
                return result;
            }

            // 2. Validate & filter [P1]-[P4] against Rx ([RP] is validated in Step 5 after [Formula] LHS expansion)
            for (int level = 1; level <= 4; level++)
            {
                foreach (string rawItem in rawNotes.PriorityRules[level])
                {
                    string item = (rawItem ?? string.Empty).Trim();
                    if (string.IsNullOrWhiteSpace(item))
                        continue;

                    if (IsPriorityGroupKeyword(item))
                    {
                        if (!DoesPriorityGroupExistInRx(item, rxCtx))
                        {
                            result.SkippableWarnings.Add($"[P{level}] '{item}' -> Skipped (no matching structure exists in Rx).");
                        }
                        else
                        {
                            filtered.PriorityRules[level].Add(item);
                        }
                        continue;
                    }

                    if (!rxCtx.ContainsStructure(item))
                    {
                        result.SkippableWarnings.Add($"[P{level}] '{item}' -> Skipped (not listed in Rx; use [RP] for Report-Only structures).");
                    }
                    else
                    {
                        filtered.PriorityRules[level].Add(item);
                    }
                }
            }

            // 3. Prepare in-memory Dry-Run StructureRegistry mirroring BuildEthosXml Steps A & B
            StructureRegistry dryRegistry = new StructureRegistry();
            HashSet<string> skippedInvalidTargetKeys = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            HashSet<string> skippedFormulaDepKeys = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            List<string> rxTargetNames = new List<string>();
            HashSet<string> validLeveledTargets = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            if (rx != null && rx.Targets != null)
            {
                foreach (RTPrescriptionTarget t in rx.Targets)
                {
                    string name = NormalizeStructureName(t.TargetId);
                    if (string.IsNullOrWhiteSpace(name))
                        continue;

                    double fxGy = DoseValueToGy(t.DosePerFraction);
                    int tFx = t.NumberOfFractions > 0 ? t.NumberOfFractions : rxFractions;
                    bool hasValidDoseAndFx = !double.IsNaN(fxGy) && fxGy > 0 && tFx > 0;
                    bool hasConstraints = HasAnyPopulatedConstraint(t.Constraints);

                    if (!hasValidDoseAndFx && (hasConstraints || name.StartsWith("PTV", StringComparison.OrdinalIgnoreCase)))
                    {
                        string key = CanonicalAliasKey(name);
                        skippedInvalidTargetKeys.Add(key);
                        skippedFormulaDepKeys.Add(key);
                        continue;
                    }

                    if (hasValidDoseAndFx)
                        validLeveledTargets.Add(name);

                    dryRegistry.GetOrRegister(name, EthosCategory.Target, isFormulaDerived: false, messages: null);
                    if (!rxTargetNames.Any(x => x.Equals(name, StringComparison.OrdinalIgnoreCase)))
                        rxTargetNames.Add(name);
                }
            }

            if (rx != null && rx.TargetConstraintsWithoutTargetLevel != null)
            {
                foreach (RTPrescriptionTargetConstraints tc in rx.TargetConstraintsWithoutTargetLevel)
                {
                    string name = NormalizeStructureName(tc.TargetId);
                    if (string.IsNullOrWhiteSpace(name))
                        continue;
                    if (!validLeveledTargets.Contains(name))
                    {
                        string key = CanonicalAliasKey(name);
                        skippedInvalidTargetKeys.Add(key);
                        skippedFormulaDepKeys.Add(key);
                    }
                }
            }

            HashSet<string> formulaDefinedLhsKeys = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (FormulaDefinition fd in rawNotes.Formulas)
            {
                if (!string.IsNullOrWhiteSpace(fd.TargetName) && !IsIterativeFormula(fd))
                {
                    formulaDefinedLhsKeys.Add(CanonicalAliasKey(fd.TargetName));
                }
            }

            if (rx != null && rx.OrgansAtRisk != null)
            {
                foreach (RTPrescriptionOrganAtRisk oar in rx.OrgansAtRisk)
                {
                    PairedOrganSpec compositePair;
                    List<string> expanded = ExpandAndNormalizeOarNames(oar.OrganAtRiskId, out compositePair);
                    if (compositePair != null)
                    {
                        dryRegistry.GetOrRegister(compositePair.LeftName, EthosCategory.OAR, isFormulaDerived: false, messages: null);
                        dryRegistry.GetOrRegister(compositePair.RightName, EthosCategory.OAR, isFormulaDerived: false, messages: null);
                    }
                    foreach (string oarName in expanded)
                    {
                        if (string.IsNullOrWhiteSpace(oarName))
                            continue;
                        bool hasUserFormula = formulaDefinedLhsKeys.Contains(CanonicalAliasKey(oarName));
                        EthosCategory cat = hasUserFormula ? EthosCategory.ControlRegion : InferCategoryForName(oarName, isFromOarList: true);
                        dryRegistry.GetOrRegister(oarName, cat, isFormulaDerived: hasUserFormula, messages: null);
                    }
                }
            }

            // 4. Validate & Dry-Run [Formula] lines top-to-bottom
            HashSet<string> earlierFormulaLhsExact = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            HashSet<string> earlierFormulaLhsCanonical = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            List<string> knownTargetNames = new List<string>(rxCtx.RxTargetNames);
            List<string> availableIterTargetNames = new List<string>(rxCtx.RxTargetNames);
            foreach (string ssTarget in rxCtx.StructureSetTargetIds)
            {
                if (!availableIterTargetNames.Any(x => x.Equals(ssTarget, StringComparison.OrdinalIgnoreCase)))
                    availableIterTargetNames.Add(ssTarget);
            }

            Func<string, bool> isKnownRhsTarget = rawToken =>
            {
                if (string.IsNullOrWhiteSpace(rawToken))
                    return false;

                string trimmed = rawToken.Trim();
                string normalized = NormalizeStructureName(trimmed);

                return rxCtx.ContainsExactStructureSetId(trimmed) ||
                       rxCtx.ContainsExactRxTarget(trimmed) ||
                       earlierFormulaLhsExact.Contains(trimmed) ||
                       earlierFormulaLhsExact.Contains(normalized);
            };

            Func<string, bool> isKnownRhsNonTarget = rawToken =>
            {
                if (string.IsNullOrWhiteSpace(rawToken))
                    return false;

                string trimmed = rawToken.Trim();
                string normalized = NormalizeStructureName(trimmed);
                string canonical = CanonicalAliasKey(normalized);

                if (rxCtx.ContainsFormulaSourceStructure(trimmed) ||
                    earlierFormulaLhsExact.Contains(trimmed) ||
                    earlierFormulaLhsExact.Contains(normalized) ||
                    earlierFormulaLhsCanonical.Contains(canonical))
                {
                    return true;
                }

                // Auto-generated derived structures are valid RHS sources when their base organ exists
                if (IsChbtAliasKey(NormalizeKey(normalized)) &&
                    (rxCtx.ContainsFormulaSourceStructure("Portal_Vein") || earlierFormulaLhsCanonical.Contains(CanonicalAliasKey("Portal_Vein"))))
                {
                    return true;
                }

                if (canonical.Equals("liver-gtvs", StringComparison.OrdinalIgnoreCase) &&
                    (rxCtx.ContainsFormulaSourceStructure("Liver") || earlierFormulaLhsCanonical.Contains(CanonicalAliasKey("Liver"))))
                {
                    return true;
                }

                if (canonical.Equals("lungs-gtvs", StringComparison.OrdinalIgnoreCase) &&
                    (rxCtx.ContainsFormulaSourceStructure("Lung_L") || rxCtx.ContainsFormulaSourceStructure("Lung_R") ||
                     earlierFormulaLhsCanonical.Contains(CanonicalAliasKey("Lung_L")) || earlierFormulaLhsCanonical.Contains(CanonicalAliasKey("Lung_R"))))
                {
                    return true;
                }

                return false;
            };

            Action<string> registerEarlierLhs = name =>
            {
                if (string.IsNullOrWhiteSpace(name))
                    return;

                string trimmed = name.Trim();
                string normalized = NormalizeStructureName(trimmed);
                earlierFormulaLhsExact.Add(trimmed);
                earlierFormulaLhsExact.Add(normalized);
                earlierFormulaLhsCanonical.Add(CanonicalAliasKey(normalized));
                if (IsChbtAliasKey(NormalizeKey(normalized)))
                {
                    earlierFormulaLhsExact.Add("CHBT");
                    earlierFormulaLhsCanonical.Add("chbt");
                }

                if (IsTargetStructureName(normalized))
                {
                    if (!knownTargetNames.Any(x => x.Equals(normalized, StringComparison.OrdinalIgnoreCase)))
                        knownTargetNames.Add(normalized);
                    if (!availableIterTargetNames.Any(x => x.Equals(normalized, StringComparison.OrdinalIgnoreCase)))
                        availableIterTargetNames.Add(normalized);
                }
            };

            Dictionary<string, EthosStructureEntry> dryAliases = new Dictionary<string, EthosStructureEntry>(StringComparer.OrdinalIgnoreCase);
            Dictionary<string, EthosStructureEntry> dryHelperCache = new Dictionary<string, EthosStructureEntry>(StringComparer.Ordinal);

            Func<FormulaDefinition, bool> tryDryRunConcreteFormula = concreteFd =>
            {
                string lhsKey = CanonicalAliasKey(concreteFd.TargetName);

                if (skippedInvalidTargetKeys.Contains(lhsKey))
                {
                    skippedFormulaDepKeys.Add(lhsKey);
                    result.SkippableWarnings.Add($"[Formula: {concreteFd.TargetName}] -> Skipped because '{concreteFd.TargetName}' is missing prescribed Dose/Fractions in Rx.");
                    return false;
                }

                // Pre-register valid concrete RHS targets so parser & GTVs/PTVs macros see them
                PreRegisterReferencedBaseTargets(concreteFd.ExpressionText, dryRegistry, skippedInvalidTargetKeys, null);

                try
                {
                    FormulaParser parser = new FormulaParser(
                        concreteFd.ExpressionText,
                        dryRegistry,
                        dryAliases,
                        skippedFormulaDepKeys,
                        null);

                    XElement exprNode = parser.Parse();
                    if (exprNode == null)
                        return false;

                    if (exprNode.Name.LocalName.Equals("Structure", StringComparison.OrdinalIgnoreCase))
                    {
                        string refId = exprNode.Element("Identifier") != null ? exprNode.Element("Identifier").Value : string.Empty;
                        EthosStructureEntry resolvedTarget = dryRegistry.FindByXmlId(refId);
                        if (resolvedTarget != null)
                        {
                            dryAliases[concreteFd.TargetName] = resolvedTarget;
                            return true;
                        }

                        if (!rxCtx.ContainsStructure(concreteFd.TargetName))
                            skippedFormulaDepKeys.Add(lhsKey);
                        result.SkippableWarnings.Add($"[Formula: {concreteFd.TargetName}] -> Bare structure assignment skipped to keep XML valid: {concreteFd.RawLine}");
                        return false;
                    }

                    string decompError;
                    if (!TryNormalizeIntersectionForEthos(concreteFd.TargetName, ref exprNode, dryRegistry, dryHelperCache, null, out decompError))
                    {
                        if (!rxCtx.ContainsStructure(concreteFd.TargetName))
                            skippedFormulaDepKeys.Add(lhsKey);
                        result.SkippableWarnings.Add($"[Formula: {concreteFd.TargetName}] -> Skipped ({decompError}): {concreteFd.RawLine}");
                        return false;
                    }

                    string validationError;
                    if (!ValidateEthosArithmeticTree(exprNode, out validationError))
                    {
                        if (!rxCtx.ContainsStructure(concreteFd.TargetName))
                            skippedFormulaDepKeys.Add(lhsKey);
                        result.SkippableWarnings.Add($"[Formula: {concreteFd.TargetName}] -> Skipped ({validationError}): {concreteFd.RawLine}");
                        return false;
                    }

                    EthosCategory lhsCat = InferCategoryForName(concreteFd.TargetName, isFromOarList: false);
                    EthosStructureEntry entry = dryRegistry.GetOrRegister(concreteFd.TargetName, lhsCat, isFormulaDerived: true, messages: null);

                    if (StructureRegistry.IsBuiltInEthosDerivedOar(entry))
                    {
                        result.SkippableWarnings.Add($"[Formula: {concreteFd.TargetName}] -> Skipped: Ethos does not allow custom derivation formulas on built-in composite OAR '{entry.Name}' ({entry.Meaning}).");
                        return false;
                    }

                    entry.ArithmeticRoot = new XElement("StructureArithmetic", exprNode);
                    if (!skippedInvalidTargetKeys.Contains(lhsKey))
                    {
                        skippedFormulaDepKeys.Remove(lhsKey);
                    }
                    return true;
                }
                catch (Exception ex)
                {
                    if (!rxCtx.ContainsStructure(concreteFd.TargetName))
                        skippedFormulaDepKeys.Add(lhsKey);
                    result.SkippableWarnings.Add($"[Formula: {concreteFd.TargetName}] -> Skipped ({ex.Message}): {concreteFd.RawLine}");
                    return false;
                }
            };

            foreach (FormulaDefinition fd in rawNotes.Formulas)
            {
                if (NormalizeKey(fd.TargetName).Equals("contourring", StringComparison.OrdinalIgnoreCase))
                {
                    filtered.Formulas.Add(fd);
                    continue;
                }

                string lhsKey = CanonicalAliasKey(fd.TargetName);

                string hyphenErr;
                if (!ValidateSubtractionHyphenSpacing(fd.ExpressionText, out hyphenErr))
                {
                    if (!rxCtx.ContainsStructure(fd.TargetName))
                        skippedFormulaDepKeys.Add(lhsKey);
                    result.SkippableWarnings.Add($"[Formula] '{fd.RawLine}' -> Skipped ({hyphenErr}).");
                    continue;
                }

                string marginErr;
                if (!ValidateFormulaMarginTokens(fd.ExpressionText, out marginErr))
                {
                    if (!rxCtx.ContainsStructure(fd.TargetName))
                        skippedFormulaDepKeys.Add(lhsKey);
                    result.SkippableWarnings.Add($"[Formula] '{fd.RawLine}' -> Skipped ({marginErr}).");
                    continue;
                }

                // Iterative target formulas (e.g., PTV[i] = GTV[i] + 3mm)
                if (IsIterativeFormula(fd))
                {
                    Match lhsIterMatch = IterativeLhsRegex.Match(fd.TargetName ?? string.Empty);
                    if (!lhsIterMatch.Success)
                    {
                        result.SkippableWarnings.Add($"[Formula] '{fd.RawLine}' -> Skipped (iterative placeholder used on RHS without matching iterative LHS, e.g., PTV[i] = GTV[i] + 3mm).");
                        continue;
                    }

                    string exprWithoutIter = IterativeRhsTokenRegex.Replace(fd.ExpressionText ?? string.Empty, string.Empty);
                    List<string> extraRhsStructs;
                    List<string> extraRhsMacros;
                    ExtractFormulaRhsReferences(exprWithoutIter, out extraRhsStructs, out extraRhsMacros);

                    List<string> unknownExtraTargets = new List<string>();
                    List<string> unknownExtraStructures = new List<string>();
                    foreach (string t in extraRhsStructs)
                    {
                        if (IsTargetStructureName(t))
                        {
                            if (!isKnownRhsTarget(t))
                                unknownExtraTargets.Add(t);
                        }
                        else if (!isKnownRhsNonTarget(t))
                        {
                            unknownExtraStructures.Add(t);
                        }
                    }

                    if (unknownExtraTargets.Count > 0 || unknownExtraStructures.Count > 0)
                    {
                        List<string> allUnknown = new List<string>(unknownExtraTargets);
                        allUnknown.AddRange(unknownExtraStructures);
                        string kindLabel = unknownExtraStructures.Count > 0 ? "structure(s)" : "target(s)";
                        result.SkippableWarnings.Add($"[Formula] '{fd.RawLine}' -> Skipped: unknown {kindLabel} [{string.Join(", ", allUnknown)}] on RHS (not found in active StructureSet, Rx, or an earlier formula LHS).");
                        continue;
                    }

                    List<string> iterExpandMsgs = new List<string>();
                    List<FormulaDefinition> expandedPairFormulas = ExpandIterativeFormulas(
                        new List<FormulaDefinition> { fd },
                        rxTargetNames,
                        activeStructureSet,
                        dryRegistry,
                        skippedInvalidTargetKeys,
                        iterExpandMsgs);

                    if (expandedPairFormulas.Count == 0)
                    {
                        result.SkippableWarnings.Add($"[Formula] '{fd.RawLine}' -> Skipped (no matching target pairs found in Rx/StructureSet for iterative formula).");
                        continue;
                    }

                    foreach (FormulaDefinition expandedFd in expandedPairFormulas)
                    {
                        if (tryDryRunConcreteFormula(expandedFd))
                        {
                            filtered.Formulas.Add(expandedFd);
                            registerEarlierLhs(expandedFd.TargetName);
                        }
                    }
                    continue;
                }

                // Concrete formula: LHS = RHS
                List<string> rhsStructs;
                List<string> rhsMacros;
                ExtractFormulaRhsReferences(fd.ExpressionText, out rhsStructs, out rhsMacros);

                // Strictly verify EVERY target and non-target structure on RHS:
                // - Targets (GTV*, PTV*, ITV*, IGTV*, CTV*): exact match in active StructureSet, Rx, or earlier formula LHS.
                // - Non-target structures (OARs/ControlRegions): match in active StructureSet (exact or catalog alias), Rx, earlier formula LHS, or BODY.
                List<string> unknownTargets = new List<string>();
                List<string> unknownNonTargets = new List<string>();
                foreach (string rs in rhsStructs)
                {
                    if (IsTargetStructureName(rs))
                    {
                        if (!isKnownRhsTarget(rs))
                        {
                            unknownTargets.Add(rs);
                        }
                    }
                    else if (!isKnownRhsNonTarget(rs))
                    {
                        unknownNonTargets.Add(rs);
                    }
                }

                foreach (string macro in rhsMacros)
                {
                    if (!DoesTargetMacroMatchAny(macro, knownTargetNames))
                    {
                        unknownTargets.Add(macro);
                    }
                }

                if (unknownTargets.Count > 0 || unknownNonTargets.Count > 0)
                {
                    if (!rxCtx.ContainsStructure(fd.TargetName))
                        skippedFormulaDepKeys.Add(lhsKey);
                    List<string> allUnknown = new List<string>(unknownTargets);
                    allUnknown.AddRange(unknownNonTargets);
                    string kindLabel = unknownNonTargets.Count > 0 ? "structure(s)" : "target(s)";
                    result.SkippableWarnings.Add($"[Formula] '{fd.RawLine}' -> Skipped: unknown {kindLabel} [{string.Join(", ", allUnknown)}] on RHS (not found in active StructureSet, Rx, or an earlier formula LHS).");
                    continue;
                }

                // Full Dry-Run parse & Ethos 4-Case check
                if (tryDryRunConcreteFormula(fd))
                {
                    filtered.Formulas.Add(fd);
                    registerEarlierLhs(fd.TargetName);

                    foreach (string rs in rhsStructs)
                    {
                        if (IsTargetStructureName(rs))
                        {
                            string normTarget = NormalizeStructureName(rs);
                            if (!knownTargetNames.Any(x => x.Equals(normTarget, StringComparison.OrdinalIgnoreCase)))
                                knownTargetNames.Add(normTarget);
                        }
                    }
                }
            }

            // 5. Validate & filter [RP] against valid structures (active StructureSet, Rx, or surviving [Formula] LHS)
            foreach (string rawItem in rawNotes.ReportOnlyRules)
            {
                string item = (rawItem ?? string.Empty).Trim();
                if (string.IsNullOrWhiteSpace(item))
                    continue;

                if (IsPriorityGroupKeyword(item))
                {
                    PairedOrganSpec eachSpec = MatchPairedEachKeyword(item);
                    bool groupExists = eachSpec != null
                        ? (isKnownRhsNonTarget(eachSpec.LeftName) || isKnownRhsNonTarget(eachSpec.RightName))
                        : DoesTargetMacroMatchAny(item, availableIterTargetNames);

                    if (!groupExists)
                    {
                        result.SkippableWarnings.Add($"[RP] '{item}' -> Skipped (no matching structure exists in active StructureSet, Rx, or [Formula]).");
                    }
                    else
                    {
                        filtered.ReportOnlyRules.Add(item);
                    }
                    continue;
                }

                bool isValidRpStructure =
                    NormalizeKey(item).Equals("contourring", StringComparison.OrdinalIgnoreCase) ||
                    (IsTargetStructureName(item) ? isKnownRhsTarget(item) : isKnownRhsNonTarget(item));

                if (!isValidRpStructure)
                {
                    result.SkippableWarnings.Add($"[RP] '{item}' -> Skipped (not found in active StructureSet, Rx, or [Formula]).");
                }
                else
                {
                    filtered.ReportOnlyRules.Add(item);
                }
            }

            result.FilteredNotes = filtered;
            return result;
        }

        private static bool DoesPriorityGroupExistInRx(string keyword, RxValidationContext rxCtx)
        {
            PairedOrganSpec eachSpec = MatchPairedEachKeyword(keyword);
            if (eachSpec != null)
            {
                return rxCtx.ContainsStructure(eachSpec.LeftName) || rxCtx.ContainsStructure(eachSpec.RightName);
            }

            return DoesTargetMacroMatchAny(keyword, rxCtx.RxTargetNames);
        }

        private static bool DoesTargetMacroMatchAny(string macro, List<string> targetNames)
        {
            if (targetNames == null || targetNames.Count == 0)
                return false;

            string upper = macro.ToUpperInvariant();
            if (upper == "TARGETS")
                return targetNames.Count > 0;
            if (upper == "PTVS")
                return targetNames.Any(t => t.StartsWith("PTV", StringComparison.OrdinalIgnoreCase));
            if (upper == "CTVS")
                return targetNames.Any(t => t.StartsWith("CTV", StringComparison.OrdinalIgnoreCase));
            if (upper == "ITVS")
                return targetNames.Any(t => t.StartsWith("ITV", StringComparison.OrdinalIgnoreCase) || t.StartsWith("IGTV", StringComparison.OrdinalIgnoreCase));
            if (upper == "GTVS")
                return targetNames.Any(t =>
                    t.StartsWith("GTV", StringComparison.OrdinalIgnoreCase) ||
                    t.StartsWith("ITV", StringComparison.OrdinalIgnoreCase) ||
                    t.StartsWith("IGTV", StringComparison.OrdinalIgnoreCase) ||
                    t.StartsWith("CTV", StringComparison.OrdinalIgnoreCase));

            return false;
        }

        #endregion

        #region 4. Ethos XML Builder & DisplayName Formatting

        private XDocument BuildEthosXml(
            Patient patient,
            RTPrescription rx,
            int rxFractions,
            ParsedUserNotes notes,
            StructureSet activeStructureSet,
            bool isAdaptive,
            bool isStereotactic,
            bool useP1OarNormalization,
            bool autoGenerateContourRing,
            List<string> messages,
            out string ethosDisplayName)
        {
            StructureRegistry registry = new StructureRegistry();

            HashSet<string> skippedInvalidTargetKeys = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            HashSet<string> skippedFormulaDepKeys = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            // ---------------------------------------------------------------------
            // Step A: Register Rx Targets with STRICT Dose & Fraction validation
            // ---------------------------------------------------------------------
            Dictionary<string, double> targetFractionDoseGyMap = new Dictionary<string, double>(StringComparer.OrdinalIgnoreCase);
            Dictionary<string, double> targetTotalDoseGyMap = new Dictionary<string, double>(StringComparer.OrdinalIgnoreCase);
            Dictionary<string, List<RTPrescriptionConstraint>> targetConstraintsMap = new Dictionary<string, List<RTPrescriptionConstraint>>(StringComparer.OrdinalIgnoreCase);
            List<string> orderedPrescriptionTargets = new List<string>();
            List<string> rxTargetNames = new List<string>();

            if (rx.Targets != null)
            {
                foreach (RTPrescriptionTarget t in rx.Targets)
                {
                    string name = NormalizeStructureName(t.TargetId);
                    if (string.IsNullOrWhiteSpace(name))
                        continue;

                    double fxGy = DoseValueToGy(t.DosePerFraction);
                    int tFx = t.NumberOfFractions > 0 ? t.NumberOfFractions : rxFractions;
                    bool hasValidDoseAndFx = !double.IsNaN(fxGy) && fxGy > 0 && tFx > 0;

                    List<RTPrescriptionConstraint> cList = t.Constraints != null
                        ? t.Constraints.ToList()
                        : new List<RTPrescriptionConstraint>();
                    bool hasConstraints = HasAnyPopulatedConstraint(cList);

                    if (!hasValidDoseAndFx)
                    {
                        if (hasConstraints || name.StartsWith("PTV", StringComparison.OrdinalIgnoreCase))
                        {
                            string key = CanonicalAliasKey(name);
                            skippedInvalidTargetKeys.Add(key);
                            skippedFormulaDepKeys.Add(key);
                            messages.Add($"[{name}] -> Missing prescribed Dose or Fractions in Rx. Skipped target, its constraints, and any dependent formulas.");
                            continue;
                        }
                        else
                        {
                            registry.GetOrRegister(name, EthosCategory.Target, isFormulaDerived: false, messages: messages);
                            if (!rxTargetNames.Any(x => x.Equals(name, StringComparison.OrdinalIgnoreCase)))
                                rxTargetNames.Add(name);
                            continue;
                        }
                    }

                    registry.GetOrRegister(name, EthosCategory.Target, isFormulaDerived: false, messages: messages);
                    if (!rxTargetNames.Any(x => x.Equals(name, StringComparison.OrdinalIgnoreCase)))
                        rxTargetNames.Add(name);

                    targetFractionDoseGyMap[name] = Truncate2Decimals(fxGy);
                    targetTotalDoseGyMap[name] = Truncate2Decimals(fxGy * tFx);

                    if (!orderedPrescriptionTargets.Any(x => x.Equals(name, StringComparison.OrdinalIgnoreCase)))
                        orderedPrescriptionTargets.Add(name);

                    if (!targetConstraintsMap.ContainsKey(name))
                        targetConstraintsMap[name] = new List<RTPrescriptionConstraint>();

                    targetConstraintsMap[name].AddRange(cList);
                }
            }

            if (rx.TargetConstraintsWithoutTargetLevel != null)
            {
                foreach (RTPrescriptionTargetConstraints tc in rx.TargetConstraintsWithoutTargetLevel)
                {
                    string name = NormalizeStructureName(tc.TargetId);
                    if (string.IsNullOrWhiteSpace(name))
                        continue;

                    if (targetFractionDoseGyMap.ContainsKey(name))
                    {
                        if (tc.Constraints != null)
                        {
                            if (!targetConstraintsMap.ContainsKey(name))
                                targetConstraintsMap[name] = new List<RTPrescriptionConstraint>();
                            targetConstraintsMap[name].AddRange(tc.Constraints);
                        }
                    }
                    else
                    {
                        string key = CanonicalAliasKey(name);
                        skippedInvalidTargetKeys.Add(key);
                        skippedFormulaDepKeys.Add(key);
                        messages.Add($"[{name}] -> Has coverage constraint(s) in Rx without prescribed Dose/Fractions (TargetConstraintsWithoutTargetLevel). Skipped target, its constraints, and any dependent formulas.");
                    }
                }
            }

            List<double> distinctRxDoseLevelsGy = targetTotalDoseGyMap
                .Where(kv => !skippedInvalidTargetKeys.Contains(CanonicalAliasKey(kv.Key)) && kv.Value > 0)
                .Select(kv => Truncate2Decimals(kv.Value))
                .Distinct()
                .OrderBy(d => d)
                .ToList();

            // Pre-collect formula LHS keys so Rx structures defined via [Formula] (e.g., Cord+5mm = Cord + 5 mm)
            // are immediately treated as formula-derived Generic healthy tissue without OAR catalog verification/warnings.
            HashSet<string> formulaDefinedLhsKeys = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (FormulaDefinition fd in notes.Formulas)
            {
                if (!string.IsNullOrWhiteSpace(fd.TargetName) && !IsIterativeFormula(fd))
                {
                    formulaDefinedLhsKeys.Add(CanonicalAliasKey(fd.TargetName));
                }
            }

            // ---------------------------------------------------------------------
            // Step B: Register Rx OARs with strict single-instance duplicate guard
            //         (If user clicked Continue Anyway on a duplicate OAR, skip it
            //          and its constraints completely and log an error.)
            // ---------------------------------------------------------------------
            List<KeyValuePair<string, List<RTPrescriptionConstraint>>> oarConstraintEntries = new List<KeyValuePair<string, List<RTPrescriptionConstraint>>>();
            Dictionary<string, string> claimedRxSingleInstanceCodes = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

            if (rx.OrgansAtRisk != null)
            {
                foreach (RTPrescriptionOrganAtRisk oar in rx.OrgansAtRisk)
                {
                    PairedOrganSpec compositePair;
                    List<string> expandedNames = ExpandAndNormalizeOarNames(oar.OrganAtRiskId, out compositePair);

                    if (compositePair != null)
                    {
                        // Ethos derives built-in composite OARs internally from Left & Right components;
                        // register both L & R without marking them as duplicate Rx constraint entries
                        // (3 organs total: Left, Right, Composite; constraints attach only to Composite).
                        registry.GetOrRegister(compositePair.LeftName, EthosCategory.OAR, isFormulaDerived: false, messages: messages);
                        registry.GetOrRegister(compositePair.RightName, EthosCategory.OAR, isFormulaDerived: false, messages: messages);
                    }

                    foreach (string oarName in expandedNames)
                    {
                        if (string.IsNullOrWhiteSpace(oarName))
                            continue;

                        bool hasUserFormula = formulaDefinedLhsKeys.Contains(CanonicalAliasKey(oarName));
                        EthosCategory previewCat;
                        CodeDefinition previewCode = StructureRegistry.PreviewCodeForName(oarName, isFromOarList: true, isFormulaDerived: hasUserFormula, out previewCat);

                        if (!StructureRegistry.IsMultiInstanceAllowed(previewCode))
                        {
                            string codeKey = StructureRegistry.GetCodeKey(previewCode);
                            string firstOwner;
                            if (claimedRxSingleInstanceCodes.TryGetValue(codeKey, out firstOwner))
                            {
                                messages.Add($"[Error] [{oarName}] -> Skipped duplicate OAR entry and its constraints (Ethos code '{previewCode.Code}' / '{previewCode.Meaning}' already used by '{firstOwner}').");
                                continue;
                            }
                            claimedRxSingleInstanceCodes[codeKey] = oarName;
                        }

                        EthosCategory cat = hasUserFormula ? EthosCategory.ControlRegion : InferCategoryForName(oarName, isFromOarList: true);
                        registry.GetOrRegister(oarName, cat, isFormulaDerived: hasUserFormula, messages: messages);

                        List<RTPrescriptionConstraint> cList = oar.Constraints != null
                            ? oar.Constraints.ToList()
                            : new List<RTPrescriptionConstraint>();

                        oarConstraintEntries.Add(new KeyValuePair<string, List<RTPrescriptionConstraint>>(oarName, cList));
                    }
                }
            }

            // ---------------------------------------------------------------------
            // Step C: Expand Iterative Formulas & Parse [Formula] entries
            // ---------------------------------------------------------------------
            bool contourRingRequestedInFormula = false;

            foreach (FormulaDefinition fd in notes.Formulas)
            {
                if (NormalizeKey(fd.TargetName).Equals("contourring", StringComparison.OrdinalIgnoreCase))
                {
                    contourRingRequestedInFormula = true;
                    continue;
                }

                if (skippedInvalidTargetKeys.Contains(CanonicalAliasKey(fd.TargetName)))
                    continue;

                if (!IsIterativeFormula(fd))
                {
                    PreRegisterReferencedBaseTargets(fd.ExpressionText, registry, skippedInvalidTargetKeys, messages);
                }
            }

            List<FormulaDefinition> expandedFormulas = ExpandIterativeFormulas(
                notes.Formulas,
                rxTargetNames,
                activeStructureSet,
                registry,
                skippedInvalidTargetKeys,
                messages);

            foreach (FormulaDefinition fd in expandedFormulas)
            {
                if (NormalizeKey(fd.TargetName).Equals("contourring", StringComparison.OrdinalIgnoreCase))
                    continue;
                if (skippedInvalidTargetKeys.Contains(CanonicalAliasKey(fd.TargetName)))
                    continue;
                PreRegisterReferencedBaseTargets(fd.ExpressionText, registry, skippedInvalidTargetKeys, messages);
            }

            Dictionary<string, EthosStructureEntry> singleStructureAliases = new Dictionary<string, EthosStructureEntry>(StringComparer.OrdinalIgnoreCase);
            Dictionary<string, EthosStructureEntry> helperCache = new Dictionary<string, EthosStructureEntry>(StringComparer.Ordinal);

            foreach (FormulaDefinition fd in expandedFormulas)
            {
                if (NormalizeKey(fd.TargetName).Equals("contourring", StringComparison.OrdinalIgnoreCase))
                {
                    contourRingRequestedInFormula = true;
                    continue;
                }

                string lhsKey = CanonicalAliasKey(fd.TargetName);

                if (skippedInvalidTargetKeys.Contains(lhsKey))
                {
                    skippedFormulaDepKeys.Add(lhsKey);
                    messages.Add($"[Formula: {fd.TargetName}] -> Skipped because '{fd.TargetName}' is missing prescribed Dose/Fractions in Rx.");
                    continue;
                }

                string hyphenError;
                if (!ValidateSubtractionHyphenSpacing(fd.ExpressionText, out hyphenError))
                {
                    skippedFormulaDepKeys.Add(lhsKey);
                    messages.Add($"[Formula: {fd.TargetName}] -> Skipped ({hyphenError}): {fd.RawLine}");
                    continue;
                }

                try
                {
                    FormulaParser parser = new FormulaParser(
                        fd.ExpressionText,
                        registry,
                        singleStructureAliases,
                        skippedFormulaDepKeys,
                        messages);

                    XElement exprNode = parser.Parse();
                    if (exprNode == null)
                        continue;

                    if (exprNode.Name.LocalName.Equals("Structure", StringComparison.OrdinalIgnoreCase))
                    {
                        string refId = exprNode.Element("Identifier") != null ? exprNode.Element("Identifier").Value : string.Empty;
                        EthosStructureEntry resolvedTarget = registry.FindByXmlId(refId);
                        if (resolvedTarget != null)
                        {
                            singleStructureAliases[fd.TargetName] = resolvedTarget;
                        }
                        else
                        {
                            skippedFormulaDepKeys.Add(lhsKey);
                            messages.Add($"[Formula: {fd.TargetName}] -> Bare structure assignment skipped to keep XML valid: {fd.RawLine}");
                        }
                        continue;
                    }

                    // Do NOT auto-append '&& BODY' for regular formulas (only ContourRing uses '& BODY').
                    // If top-level Intersection has compound operands (e.g., (GTV + 0.3 cm) && (bowel_PRV + stomach_PRV)),
                    // decompose them into Ethos-safe helper ControlRegions so Ethos Case Intersection stays 100% valid.
                    string decompError;
                    if (!TryNormalizeIntersectionForEthos(fd.TargetName, ref exprNode, registry, helperCache, messages, out decompError))
                    {
                        skippedFormulaDepKeys.Add(lhsKey);
                        messages.Add($"[Formula: {fd.TargetName}] -> Skipped to prevent Ethos crash ({decompError}): {fd.RawLine}");
                        continue;
                    }

                    string validationError;
                    if (!ValidateEthosArithmeticTree(exprNode, out validationError))
                    {
                        skippedFormulaDepKeys.Add(lhsKey);
                        messages.Add($"[Formula: {fd.TargetName}] -> Skipped to prevent Ethos crash ({validationError}): {fd.RawLine}");
                        continue;
                    }

                    EthosCategory lhsCat = InferCategoryForName(fd.TargetName, isFromOarList: false);
                    EthosStructureEntry entry = registry.GetOrRegister(fd.TargetName, lhsCat, isFormulaDerived: true, messages: messages);

                    if (StructureRegistry.IsBuiltInEthosDerivedOar(entry))
                    {
                        messages.Add($"[Formula: {fd.TargetName}] -> Skipped: Ethos does not allow custom derivation formulas on built-in composite OAR '{entry.Name}' ({entry.Meaning}).");
                        continue;
                    }

                    entry.ArithmeticRoot = new XElement("StructureArithmetic", exprNode);

                    if (!skippedInvalidTargetKeys.Contains(lhsKey))
                    {
                        skippedFormulaDepKeys.Remove(lhsKey);
                    }
                }
                catch (Exception ex)
                {
                    skippedFormulaDepKeys.Add(lhsKey);
                    messages.Add($"[Formula: {fd.TargetName}] -> Skipped ({ex.Message}): {fd.RawLine}");
                }
            }

            // Step C2: Auto-formula fallbacks for Liver-GTVs / LiverEff, Lungs-GTVs / LungsEff, and CHBT
            // (Built-in composite OARs such as Both_kidneys, Both_lungs, Both_parotids, Both_breasts,
            //  Both_femurs, Hippocampi, and Cochleas are derived automatically by Ethos; no ContouringProtocol needed.)
            ApplyLiverEffAutoFormulaFallback(registry, messages);
            ApplyLungsMinusGtvsAutoFormulaFallback(registry, messages);
            ApplyChbtAutoFormulaFallback(registry, messages);

            // Step D: ContourRing (All PTVs combined, Ethos Case Margin)
            if (autoGenerateContourRing || contourRingRequestedInFormula)
            {
                BuildSpecialContourRing(registry, messages);
            }

            // Step D2: Create Priority-Only Structures (listed in [P1]-[P4]/[RP] but not in Rx/Formula)
            RegisterPriorityOnlyStructures(notes, registry, skippedInvalidTargetKeys, messages);

            // Step D3: Post-formula check for Rx structures missing in StructureSet with no formula
            if (activeStructureSet != null)
            {
                foreach (KeyValuePair<string, List<RTPrescriptionConstraint>> oarPair in oarConstraintEntries)
                {
                    EthosStructureEntry entry = registry.FindByName(oarPair.Key);
                    if (entry != null &&
                        entry.ArithmeticRoot == null &&
                        !StructureExistsNonEmptyInSet(activeStructureSet, entry.Name) &&
                        IsFormulaDerivableName(entry.Name))
                    {
                        messages.Add($"[{entry.Name}] -> Not found in active StructureSet and no [Formula] was defined; please verify contouring in Ethos.");
                    }
                }
            }

            // Step E: Assign Fixed Colors (all Planning target volumes = Magenta 4294902015) + Random Pool
            registry.AssignColors();

            List<string> liverSubtractTargetNames = ResolveOrganSubtractTargetNames(registry, "Liver-GTVs");
            List<string> lungsSubtractTargetNames = ResolveOrganSubtractTargetNames(registry, "Lungs-GTVs");

            // ---------------------------------------------------------------------
            // Step F: Build Objectives (Duplicate Filter + Default Priority = 4)
            // ---------------------------------------------------------------------
            Dictionary<int, int> priorityCounters = new Dictionary<int, int> { { 1, 0 }, { 2, 0 }, { 3, 0 }, { 4, 0 } };
            HashSet<string> exportedSignatures = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            XElement prescriptionTargetsEl = new XElement("PrescriptionTargets");
            foreach (string targetName in orderedPrescriptionTargets)
            {
                if (skippedInvalidTargetKeys.Contains(CanonicalAliasKey(targetName)))
                    continue;

                EthosStructureEntry targetEntry = registry.FindByName(targetName);
                if (targetEntry == null || !targetFractionDoseGyMap.ContainsKey(targetName))
                    continue;

                double fxGy = targetFractionDoseGyMap[targetName];
                XElement objectivesEl = new XElement("Objectives");

                List<RTPrescriptionConstraint> constraints = targetConstraintsMap.ContainsKey(targetName)
                    ? targetConstraintsMap[targetName]
                    : new List<RTPrescriptionConstraint>();

                foreach (RTPrescriptionConstraint c in constraints)
                {
                    ParsedConstraint pc = ParseStandardTargetConstraint(c, targetName, messages);
                    if (pc == null)
                        continue;

                    if (!ValidateEthosObjectiveBounds(targetName, pc, messages))
                        continue;

                    string sig = BuildConstraintSignature(targetEntry.XmlId, pc);
                    if (!exportedSignatures.Add(sig))
                        continue;

                    int? priority = ResolvePriority(targetEntry, notes, registry, messages);
                    objectivesEl.Add(BuildObjectiveXml(null, pc, priority, priorityCounters));
                }

                prescriptionTargetsEl.Add(
                    new XElement("PrescriptionTarget",
                        new XElement("StructureId", targetEntry.XmlId),
                        new XElement("FractionDoseGy", Format2Decimals(fxGy)),
                        new XElement("QualityIndices"),
                        objectivesEl));
            }

            XElement phaseOarObjectivesEl = new XElement("PhaseOARObjectives");
            foreach (KeyValuePair<string, List<RTPrescriptionConstraint>> oarPair in oarConstraintEntries)
            {
                string oarName = oarPair.Key;
                List<RTPrescriptionConstraint> constraints = oarPair.Value;
                EthosStructureEntry oarEntry = registry.FindByName(oarName);
                if (oarEntry == null)
                    continue;

                bool hasAnyPopulatedConstraint = false;

                foreach (RTPrescriptionConstraint c in constraints)
                {
                    string v1 = SafeValueToString(c.Value1);
                    string v2 = SafeValueToString(c.Value2);
                    if (string.IsNullOrWhiteSpace(v1) && string.IsNullOrWhiteSpace(v2))
                    {
                        continue;
                    }

                    hasAnyPopulatedConstraint = true;
                    List<string> organSubtractTargets = CanonicalAliasKey(oarName).Equals("lungs-gtvs", StringComparison.OrdinalIgnoreCase)
                        ? lungsSubtractTargetNames
                        : liverSubtractTargetNames;

                    ParsedConstraint pc = ParseOarConstraint(
                        c,
                        oarName,
                        activeStructureSet,
                        distinctRxDoseLevelsGy,
                        organSubtractTargets,
                        messages);
                    if (pc == null)
                        continue;

                    if (!ValidateEthosObjectiveBounds(oarName, pc, messages))
                        continue;

                    string sig = BuildConstraintSignature(oarEntry.XmlId, pc);
                    if (!exportedSignatures.Add(sig))
                        continue;

                    int? priority = ResolvePriority(oarEntry, notes, registry, messages);
                    phaseOarObjectivesEl.Add(BuildObjectiveXml(oarEntry.XmlId, pc, priority, priorityCounters));
                }

                if (!hasAnyPopulatedConstraint)
                {
                    messages.Add($"[{oarName}] -> No constraint");
                }
            }

            // Default Report-Value-Only MaximumDose objective for ContourRing (if ContourRing exists and has no MaximumDose yet)
            EthosStructureEntry contourRingEntry = registry.FindByName("ContourRing");
            if (contourRingEntry != null)
            {
                bool alreadyHasMaxDose = phaseOarObjectivesEl.Elements("Objective").Any(o =>
                    string.Equals((string)o.Element("StructureId"), contourRingEntry.XmlId, StringComparison.OrdinalIgnoreCase) &&
                    o.Element("ClinicalGoal") != null &&
                    string.Equals((string)o.Element("ClinicalGoal").Element("Type"), "MaximumDose", StringComparison.OrdinalIgnoreCase));

                if (!alreadyHasMaxDose)
                {
                    phaseOarObjectivesEl.Add(
                        new XElement("Objective",
                            new XElement("StructureId", contourRingEntry.XmlId),
                            new XElement("ClinicalGoal",
                                new XElement("Type", "MaximumDose"),
                                new XElement("Volume",
                                    new XElement("Value", "0"),
                                    new XElement("Unit", "Absolute")))));
                }
            }

            // Default Report-Value-Only MaximumDose objective for any [RP] OAR/ControlRegion that has no constraints yet
            AddDefaultReportOnlyMaxDoseObjectives(notes, registry, phaseOarObjectivesEl);

            // ---------------------------------------------------------------------
            // Step G: Assemble Final <TreatmentInstruction> Document (NO <Notes> tag)
            // ---------------------------------------------------------------------
            ethosDisplayName = BuildEthosDisplayName(
                patient,
                notes,
                targetTotalDoseGyMap,
                skippedInvalidTargetKeys);

            XElement root = new XElement("TreatmentInstruction",
                new XElement("SchemaVersion", "2.0"),
                new XElement("Identifier", Guid.NewGuid().ToString()),
                new XElement("DisplayName", ethosDisplayName),
                new XElement("AnatomicalRegion", notes.AnatomicalRegion),
                new XElement("AnatomicalSite", notes.AnatomicalSite));

            if (!string.IsNullOrWhiteSpace(notes.Laterality) &&
                !notes.Laterality.Equals("None", StringComparison.OrdinalIgnoreCase))
            {
                root.Add(new XElement("Laterality", notes.Laterality));
            }

            root.Add(BuildStructureGroupElement("OARs", registry.GetByCategory(EthosCategory.OAR)));
            root.Add(BuildStructureGroupElement("Targets", registry.GetByCategory(EthosCategory.Target)));
            root.Add(BuildStructureGroupElement("ControlRegions", registry.GetByCategory(EthosCategory.ControlRegion)));
            root.Add(new XElement("TargetEvaluationPoints"));

            bool hasBolus = !string.IsNullOrWhiteSpace(rx.BolusThickness);

            XElement phaseEl = new XElement("Phase",
                new XAttribute("Id", "1"),
                new XAttribute("Adaptive", isAdaptive ? "true" : "false"),
                new XAttribute("Bolus", hasBolus ? "true" : "false"),
                new XAttribute("Stereotactic", isStereotactic ? "true" : "false"),
                new XElement("TreatmentFrequency", new XElement("OneSessionPerDay")),
                prescriptionTargetsEl);

            if (phaseOarObjectivesEl.HasElements)
            {
                phaseEl.Add(phaseOarObjectivesEl);
            }

            phaseEl.Add(
                new XElement("Normalization",
                    new XElement("Type", useP1OarNormalization ? "P1OarGoalsNormalization" : "NoNormalization")),
                new XElement("MotionManagement", new XAttribute("IsEnabled", "false")));

            root.Add(new XElement("Phases", phaseEl));

            XElement sessionsEl = new XElement("PrescribedSessions");
            for (int i = 1; i <= rxFractions; i++)
            {
                sessionsEl.Add(
                    new XElement("Session",
                        new XAttribute("Id", i.ToString(CultureInfo.InvariantCulture)),
                        new XElement("ReferencedPhase", "1"),
                        new XElement("Imaging", "None")));
            }
            root.Add(sessionsEl);

            return new XDocument(new XDeclaration("1.0", "utf-8", null), root);
        }

        // Format: z_{MRN}_{Last3}_{Site}{Lat}_{HighestPTVGy}Gy
        private static string BuildEthosDisplayName(
            Patient patient,
            ParsedUserNotes notes,
            Dictionary<string, double> targetTotalDoseGyMap,
            HashSet<string> skippedInvalidTargetKeys)
        {
            string mrn = (patient.Id ?? string.Empty).Trim();

            string cleanLast = Regex.Replace(patient.LastName ?? string.Empty, @"[^A-Za-z]", string.Empty).ToUpperInvariant();
            string last3 = cleanLast.Length >= 3 ? cleanLast.Substring(0, 3) : cleanLast;

            string siteClean = Regex.Replace(notes.AnatomicalSite ?? string.Empty, @"[^A-Za-z0-9]", string.Empty);
            string lat = (notes.Laterality ?? string.Empty).Trim();
            string latShort = string.Empty;
            if (lat.Equals("Left", StringComparison.OrdinalIgnoreCase)) latShort = "L";
            else if (lat.Equals("Right", StringComparison.OrdinalIgnoreCase)) latShort = "R";
            else if (lat.Equals("Bilateral", StringComparison.OrdinalIgnoreCase)) latShort = "B";
            string sitePart = siteClean + latShort;

            var validTargets = targetTotalDoseGyMap
                .Where(kv => !skippedInvalidTargetKeys.Contains(CanonicalAliasKey(kv.Key)) && kv.Value > 0)
                .ToList();

            var ptvTargets = validTargets
                .Where(kv => kv.Key.StartsWith("PTV", StringComparison.OrdinalIgnoreCase))
                .ToList();

            double highestDoseGy = 0;
            if (ptvTargets.Count > 0)
                highestDoseGy = ptvTargets.Max(kv => kv.Value);
            else if (validTargets.Count > 0)
                highestDoseGy = validTargets.Max(kv => kv.Value);

            string dosePart = highestDoseGy > 0 ? $"{Format2Decimals(highestDoseGy)}Gy" : string.Empty;

            List<string> parts = new List<string> { "z", mrn, last3, sitePart };
            if (!string.IsNullOrEmpty(dosePart)) parts.Add(dosePart);

            return string.Join("_", parts.Where(p => !string.IsNullOrEmpty(p)));
        }

        // Ethos-safe ContourRing builder (All PTVs combined):
        // - If 1 PTV: ContourRing = Intersection(AnisotropicMargin(PTV1, 30,30,20,30,30,20), Body) [Case Margin]
        // - If >1 PTVs: AllPTVs_Union = Union(PTVs) [Case Combination], then ContourRing = Intersection(AnisotropicMargin(AllPTVs_Union, ...), Body)
        private void BuildSpecialContourRing(StructureRegistry registry, List<string> messages)
        {
            List<EthosStructureEntry> allPtvs = registry.GetByCategory(EthosCategory.Target)
                .Where(t => t.Name.StartsWith("PTV", StringComparison.OrdinalIgnoreCase))
                .ToList();

            if (allPtvs.Count == 0)
            {
                messages.Add("[ContourRing] -> Skipped: no valid PTVs exist in the template.");
                return;
            }

            EthosStructureEntry marginSource;

            if (allPtvs.Count == 1)
            {
                marginSource = allPtvs[0];
            }
            else
            {
                XElement unionExpr = CreateStructureOperandXml(allPtvs[0]);
                for (int i = 1; i < allPtvs.Count; i++)
                {
                    unionExpr = new XElement("Union",
                        new XElement("Operands", unionExpr, CreateStructureOperandXml(allPtvs[i])));
                }

                EthosStructureEntry unionEntry = registry.GetOrRegister("AllPTVs_Union", EthosCategory.ControlRegion, isFormulaDerived: true, messages: messages);
                unionEntry.ArithmeticRoot = new XElement("StructureArithmetic", unionExpr);
                marginSource = unionEntry;
            }

            XElement anisoMargin = CreateAnisotropicMarginXml(CreateStructureOperandXml(marginSource), 30.0, 30.0, 20.0, 30.0, 30.0, 20.0);
            XElement withBody = new XElement("Intersection",
                new XElement("Operands", anisoMargin, CreateBodyOperandXml()));

            EthosStructureEntry ringEntry = registry.GetOrRegister("ContourRing", EthosCategory.ControlRegion, isFormulaDerived: true, messages: messages);
            ringEntry.ArithmeticRoot = new XElement("StructureArithmetic", withBody);
            if (messages != null)
            {
                messages.Add("[ContourRing] -> Formula auto-generated; please delete the ContourRing formula in Ethos after generating the contour.");
            }
        }

        // Creates structures listed in [RP] (Report Only) even if they did not appear in Rx or [Formula]
        // (without adding any constraints, respecting single-instance OAR uniqueness).
        // Note: [P1]-[P4] structures are strictly validated to exist in Rx before XML generation.
        private void RegisterPriorityOnlyStructures(
            ParsedUserNotes notes,
            StructureRegistry registry,
            HashSet<string> skippedInvalidTargetKeys,
            List<string> messages)
        {
            List<string> allPriorityItems = new List<string>(notes.ReportOnlyRules);

            foreach (string rawItem in allPriorityItems)
            {
                string trimmed = (rawItem ?? string.Empty).Trim();
                if (string.IsNullOrWhiteSpace(trimmed))
                    continue;

                // Expand *_each in [RP] (e.g., Kidney_each -> Kidney_L & Kidney_R) so both sides export in XML
                PairedOrganSpec eachSpec = MatchPairedEachKeyword(trimmed);
                List<string> candidateNames = new List<string>();
                if (eachSpec != null)
                {
                    candidateNames.Add(eachSpec.LeftName);
                    candidateNames.Add(eachSpec.RightName);
                }
                else if (IsPriorityGroupKeyword(trimmed))
                {
                    continue;
                }
                else
                {
                    candidateNames.Add(NormalizeStructureName(trimmed));
                }

                foreach (string cleanName in candidateNames)
                {
                    if (string.IsNullOrWhiteSpace(cleanName))
                        continue;

                    if (skippedInvalidTargetKeys.Contains(CanonicalAliasKey(cleanName)))
                        continue;

                    if (registry.FindByName(cleanName) != null)
                        continue;

                    // Respect single-instance OAR uniqueness before creating
                    EthosCategory previewCat;
                    CodeDefinition previewCode = StructureRegistry.PreviewCodeForName(cleanName, isFromOarList: true, isFormulaDerived: false, out previewCat);
                    if (!StructureRegistry.IsMultiInstanceAllowed(previewCode))
                    {
                        EthosStructureEntry existingByCode = registry.FindByCode(previewCode.Schema, previewCode.Code);
                        if (existingByCode != null)
                            continue;
                    }

                    EthosCategory cat = InferCategoryForName(cleanName, isFromOarList: true);
                    registry.GetOrRegister(cleanName, cat, isFormulaDerived: false, messages: messages);
                }
            }
        }

        // Adds a default Report-Value-Only MaximumDose objective (no Qualifier/Dose/Priority) for any
        // non-target [RP] structure (OAR or ControlRegion) that has no objectives yet in <PhaseOARObjectives>.
        private void AddDefaultReportOnlyMaxDoseObjectives(
            ParsedUserNotes notes,
            StructureRegistry registry,
            XElement phaseOarObjectivesEl)
        {
            if (notes == null || notes.ReportOnlyRules == null || notes.ReportOnlyRules.Count == 0 ||
                registry == null || phaseOarObjectivesEl == null)
            {
                return;
            }

            List<EthosStructureEntry> candidates = new List<EthosStructureEntry>();
            candidates.AddRange(registry.GetByCategory(EthosCategory.OAR));
            candidates.AddRange(registry.GetByCategory(EthosCategory.ControlRegion));

            foreach (EthosStructureEntry entry in candidates)
            {
                if (!MatchesAnyRule(entry, notes.ReportOnlyRules, registry, null))
                    continue;

                bool alreadyHasObjective = phaseOarObjectivesEl.Elements("Objective").Any(o =>
                    string.Equals((string)o.Element("StructureId"), entry.XmlId, StringComparison.OrdinalIgnoreCase));

                if (!alreadyHasObjective)
                {
                    phaseOarObjectivesEl.Add(
                        new XElement("Objective",
                            new XElement("StructureId", entry.XmlId),
                            new XElement("ClinicalGoal",
                                new XElement("Type", "MaximumDose"),
                                new XElement("Volume",
                                    new XElement("Value", "0"),
                                    new XElement("Unit", "Absolute")))));
                }
            }
        }

        private XElement BuildStructureGroupElement(string groupName, IEnumerable<EthosStructureEntry> entries)
        {
            XElement groupEl = new XElement(groupName);
            foreach (EthosStructureEntry s in entries)
            {
                XElement schemaVerEl = string.IsNullOrEmpty(s.SchemaVersion)
                    ? new XElement("SchemaVersion")
                    : new XElement("SchemaVersion", s.SchemaVersion);

                XElement structEl = new XElement("Structure",
                    new XAttribute("Id", s.XmlId),
                    new XElement("Code", s.Code),
                    new XElement("Schema", s.Schema),
                    schemaVerEl,
                    new XElement("Meaning", s.Meaning),
                    new XElement("Color", s.ColorArgb.ToString(CultureInfo.InvariantCulture)),
                    new XElement("Name", s.Name));

                if (s.ArithmeticRoot != null)
                {
                    string innerXml = SerializeStructureArithmetic(s.ArithmeticRoot);
                    structEl.Add(new XElement("ContouringProtocol", new XCData(innerXml)));
                }

                groupEl.Add(structEl);
            }
            return groupEl;
        }

        private bool HasAnyPopulatedConstraint(IEnumerable<RTPrescriptionConstraint> constraints)
        {
            if (constraints == null)
                return false;

            foreach (RTPrescriptionConstraint c in constraints)
            {
                string v1 = SafeValueToString(c.Value1);
                string v2 = SafeValueToString(c.Value2);
                if (!string.IsNullOrWhiteSpace(v1) || !string.IsNullOrWhiteSpace(v2))
                    return true;
            }

            return false;
        }

        #endregion

        #region 5. Priority Resolution ([P1]-[P4], [RP]; Default: Targets = 2, OARs = 4)

        private int? ResolvePriority(EthosStructureEntry entry, ParsedUserNotes notes, StructureRegistry registry, List<string> messages)
        {
            if (MatchesAnyRule(entry, notes.ReportOnlyRules, registry, messages))
                return null;

            for (int level = 1; level <= 4; level++)
            {
                if (MatchesAnyRule(entry, notes.PriorityRules[level], registry, messages))
                    return level;
            }

            return entry != null && entry.Category == EthosCategory.Target ? 2 : 4;
        }

        private bool MatchesAnyRule(EthosStructureEntry entry, List<string> rules, StructureRegistry registry, List<string> messages)
        {
            string normEntry = CanonicalAliasKey(entry.Name);

            foreach (string rule in rules)
            {
                string r = rule.Trim();
                if (string.IsNullOrEmpty(r))
                    continue;

                if (r.Equals("Targets", StringComparison.OrdinalIgnoreCase))
                {
                    if (entry.Category == EthosCategory.Target)
                        return true;
                }
                else if (r.Equals("PTVs", StringComparison.OrdinalIgnoreCase))
                {
                    if (entry.Category == EthosCategory.Target && entry.Name.StartsWith("PTV", StringComparison.OrdinalIgnoreCase))
                        return true;
                }
                else if (r.Equals("GTVs", StringComparison.OrdinalIgnoreCase))
                {
                    List<EthosStructureEntry> gtvMembers = registry.GetGtvGroupMembers(messages);
                    if (gtvMembers.Any(g => g.XmlId == entry.XmlId))
                        return true;
                }
                else if (r.Equals("CTVs", StringComparison.OrdinalIgnoreCase))
                {
                    if (entry.Category == EthosCategory.Target && entry.Name.StartsWith("CTV", StringComparison.OrdinalIgnoreCase))
                        return true;
                }
                else if (MatchPairedEachKeyword(r) != null)
                {
                    PairedOrganSpec eachSpec = MatchPairedEachKeyword(r);
                    if (entry.Category == EthosCategory.OAR &&
                        entry.Schema.Equals("FMA", StringComparison.OrdinalIgnoreCase) &&
                        (entry.Code.Equals(eachSpec.LeftCode, StringComparison.OrdinalIgnoreCase) ||
                         entry.Code.Equals(eachSpec.RightCode, StringComparison.OrdinalIgnoreCase)))
                    {
                        return true;
                    }
                }
                else if (CanonicalAliasKey(r).Equals(normEntry, StringComparison.OrdinalIgnoreCase))
                {
                    return true;
                }
                else if (entry.Category == EthosCategory.OAR)
                {
                    // Also allow alias match via shared verified OAR code (e.g., "SmallBowel" matching "Bowel_Small")
                    EthosCategory rCat;
                    CodeDefinition rCode = StructureRegistry.PreviewCodeForName(r, isFromOarList: true, isFormulaDerived: false, out rCat);
                    if (rCat == EthosCategory.OAR &&
                        !StructureRegistry.IsMultiInstanceAllowed(rCode) &&
                        rCode.Schema.Equals(entry.Schema, StringComparison.OrdinalIgnoreCase) &&
                        rCode.Code.Equals(entry.Code, StringComparison.OrdinalIgnoreCase))
                    {
                        return true;
                    }
                }
            }

            return false;
        }

        private static bool IsPriorityGroupKeyword(string token)
        {
            return token.Equals("Targets", StringComparison.OrdinalIgnoreCase) ||
                   token.Equals("PTVs", StringComparison.OrdinalIgnoreCase) ||
                   token.Equals("GTVs", StringComparison.OrdinalIgnoreCase) ||
                   token.Equals("CTVs", StringComparison.OrdinalIgnoreCase) ||
                   token.Equals("ITVs", StringComparison.OrdinalIgnoreCase) ||
                   MatchPairedEachKeyword(token) != null;
        }

        #endregion
    }
}
