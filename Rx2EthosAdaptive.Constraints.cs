// ==============================================================================
// Rx2EthosAdaptive.Constraints.cs — Copyright (c) 2026 Xueyan Lu (MIT License)
// DISCLAIMER: Provided "AS IS" without warranty of any kind. Not a medical device.
// Users assume sole responsibility for testing, validation, and independent
// verification prior to clinical use. The author assumes no responsibility or
// liability for any clinical error. See Rx2EthosAdaptive.cs and LICENSE for details.
// ==============================================================================
using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.RegularExpressions;
using System.Windows.Media.Media3D;
using System.Xml.Linq;
using VMS.TPS.Common.Model.API;
using VMS.TPS.Common.Model.Types;

namespace VMS.TPS
{
    public partial class Script
    {
        private class ParsedConstraint
        {
            public string EthosType;          // DoseVolume, VolumeDose, MeanDose, MaximumDose, MinimumDose
            public string Qualifier;          // ShouldBeLessOrEqual, ShouldBeMoreOrEqual
            public bool HasVolume;
            public double VolumeValue;
            public string VolumeUnit;         // Absolute (cc), Relative (%)
            public bool HasDose;
            public double DoseValue;          // Gy (Absolute) or % (Relative)
            public string DoseUnit;           // Absolute, Relative
            public bool HasVariation;
            public string VariationQualifier; // Defaults to Qualifier if null/empty
            public double VariationVolumeValue;
            public double VariationDoseValue;
        }

        #region 6. Constraint Parsers & Read-Only StructureSet Volume Computation (incl. Liver-GTVs)

        private ParsedConstraint ParseStandardTargetConstraint(RTPrescriptionConstraint c, string targetName, List<string> messages)
        {
            string v1 = SafeValueToString(c.Value1);
            string v2 = SafeValueToString(c.Value2);
            string u1 = (c.Unit1 ?? string.Empty).Trim();
            string u2 = (c.Unit2 ?? string.Empty).Trim();

            if (string.IsNullOrWhiteSpace(v1) && string.IsNullOrWhiteSpace(v2))
                return null;

            double num1, num2;

            switch (c.ConstraintType)
            {
                case RTPrescriptionConstraintType.MinimumDose:
                    if (!TryParseCleanDouble(v1, out num1)) return null;
                    return new ParsedConstraint
                    {
                        EthosType = "MinimumDose",
                        Qualifier = "ShouldBeMoreOrEqual",
                        HasVolume = true,
                        VolumeValue = 0,
                        VolumeUnit = "Absolute",
                        HasDose = true,
                        DoseValue = ConvertDoseToGyOrPercent(num1, u1),
                        DoseUnit = IsDoseUnit(u1) ? "Absolute" : "Relative"
                    };

                case RTPrescriptionConstraintType.MaximumDose:
                    if (!TryParseCleanDouble(v1, out num1)) return null;
                    return new ParsedConstraint
                    {
                        EthosType = "MaximumDose",
                        Qualifier = "ShouldBeLessOrEqual",
                        HasVolume = true,
                        VolumeValue = 0,
                        VolumeUnit = "Absolute",
                        HasDose = true,
                        DoseValue = ConvertDoseToGyOrPercent(num1, u1),
                        DoseUnit = IsDoseUnit(u1) ? "Absolute" : "Relative"
                    };

                case RTPrescriptionConstraintType.MinimumDvhDose:
                    if (!TryParseCleanDouble(v1, out num1) || !TryParseCleanDouble(v2, out num2)) return null;
                    {
                        double volVal = Truncate2Decimals(num1);
                        string volUnit = IsVolumeCcUnit(u1) ? "Absolute" : "Relative";
                        double doseVal = ConvertDoseToGyOrPercent(num2, u2);
                        string doseUnit = IsDoseUnit(u2) ? "Absolute" : "Relative";

                        // For all targets: V100% >= 95% or V95% >= 95% upgrades to
                        // ClinicalGoal V{100|95}% > 98% (ShouldBeMore) with AcceptableVariation >= 95% (ShouldBeMoreOrEqual).
                        bool isRelativeCoverage95 =
                            volUnit.Equals("Relative", StringComparison.OrdinalIgnoreCase) &&
                            doseUnit.Equals("Relative", StringComparison.OrdinalIgnoreCase) &&
                            Math.Abs(volVal - 95.0) < 1e-6 &&
                            (Math.Abs(doseVal - 100.0) < 1e-6 || Math.Abs(doseVal - 95.0) < 1e-6);

                        if (isRelativeCoverage95)
                        {
                            return new ParsedConstraint
                            {
                                EthosType = "VolumeDose",
                                Qualifier = "ShouldBeMore",
                                HasVolume = true,
                                VolumeValue = 98.0,
                                VolumeUnit = "Relative",
                                HasDose = true,
                                DoseValue = doseVal,
                                DoseUnit = "Relative",
                                HasVariation = true,
                                VariationQualifier = "ShouldBeMoreOrEqual",
                                VariationVolumeValue = 95.0,
                                VariationDoseValue = doseVal
                            };
                        }

                        return new ParsedConstraint
                        {
                            EthosType = "VolumeDose",
                            Qualifier = "ShouldBeMoreOrEqual",
                            HasVolume = true,
                            VolumeValue = volVal,
                            VolumeUnit = volUnit,
                            HasDose = true,
                            DoseValue = doseVal,
                            DoseUnit = doseUnit
                        };
                    }

                case RTPrescriptionConstraintType.MaximumDvhDose:
                    if (!TryParseCleanDouble(v1, out num1) || !TryParseCleanDouble(v2, out num2)) return null;
                    return new ParsedConstraint
                    {
                        EthosType = "VolumeDose",
                        Qualifier = "ShouldBeLessOrEqual",
                        HasVolume = true,
                        VolumeValue = Truncate2Decimals(num1),
                        VolumeUnit = IsVolumeCcUnit(u1) ? "Absolute" : "Relative",
                        HasDose = true,
                        DoseValue = ConvertDoseToGyOrPercent(num2, u2),
                        DoseUnit = IsDoseUnit(u2) ? "Absolute" : "Relative"
                    };

                default:
                    messages.Add($"[{targetName}] -> {v1}{u1} < {v2}{u2}");
                    return null;
            }
        }

        private ParsedConstraint ParseOarConstraint(
            RTPrescriptionConstraint c,
            string oarName,
            StructureSet activeStructureSet,
            List<double> distinctRxDoseLevelsGy,
            List<string> liverSubtractTargetNames,
            List<string> messages)
        {
            string v1 = SafeValueToString(c.Value1);
            string v2 = SafeValueToString(c.Value2);
            string u1 = (c.Unit1 ?? string.Empty).Trim();
            string u2 = (c.Unit2 ?? string.Empty).Trim();

            if (c.ConstraintType == RTPrescriptionConstraintType.MaximumDose)
            {
                double doseNum;
                if (!TryParseCleanDouble(v1, out doseNum) || IsRelativeUnit(u1))
                {
                    messages.Add($"[{oarName}] -> Max < {v1}{u1}");
                    return null;
                }

                return new ParsedConstraint
                {
                    EthosType = "MaximumDose",
                    Qualifier = "ShouldBeLessOrEqual",
                    HasVolume = true,
                    VolumeValue = 0,
                    VolumeUnit = "Absolute",
                    HasDose = true,
                    DoseValue = ConvertDoseToGyOrPercent(doseNum, u1),
                    DoseUnit = "Absolute"
                };
            }

            if (c.ConstraintType == RTPrescriptionConstraintType.MaximumMeanDose)
            {
                double doseNum;
                if (!TryParseCleanDouble(v1, out doseNum) || IsRelativeUnit(u1))
                {
                    messages.Add($"[{oarName}] -> Mean < {v1}{u1}");
                    return null;
                }

                return new ParsedConstraint
                {
                    EthosType = "MeanDose",
                    Qualifier = "ShouldBeLessOrEqual",
                    HasVolume = false,
                    HasDose = true,
                    DoseValue = ConvertDoseToGyOrPercent(doseNum, u1),
                    DoseUnit = "Absolute"
                };
            }

            if (c.ConstraintType == RTPrescriptionConstraintType.FreeText)
            {
                return ParseFreeTextOarConstraint(
                    v1,
                    u1,
                    v2,
                    u2,
                    oarName,
                    activeStructureSet,
                    distinctRxDoseLevelsGy,
                    liverSubtractTargetNames,
                    messages);
            }

            messages.Add($"[{oarName}] -> {v1}{u1} < {v2}{u2}");
            return null;
        }

        private ParsedConstraint ParseFreeTextOarConstraint(
            string val1,
            string unit1,
            string val2,
            string unit2,
            string oarName,
            StructureSet activeStructureSet,
            List<double> distinctRxDoseLevelsGy,
            List<string> liverSubtractTargetNames,
            List<string> messages)
        {
            string leftRaw = (val1 + unit1).Trim();
            string rightRaw = (val2 + unit2).Trim();
            string warningText = $"[{oarName}] -> {leftRaw} < {rightRaw}";

            string leftCompact = NormalizeLeadingDotDecimals(Regex.Replace(leftRaw, @"\s+", string.Empty));
            string rightCompact = NormalizeLeadingDotDecimals(Regex.Replace(rightRaw, @"\s+", string.Empty));

            bool isMvs = leftCompact.StartsWith("mvs", StringComparison.OrdinalIgnoreCase);

            // Strict allowed character check: '>' is allowed ONLY in MVS constraints
            string disallowedPattern = isMvs ? @"[^a-zA-Z0-9\.%\->\s]" : @"[^a-zA-Z0-9\.%\-\s]";
            if (Regex.IsMatch(leftRaw + rightRaw, disallowedPattern))
            {
                messages.Add(warningText);
                return null;
            }

            // ---------------------------------------------------------------------
            // MVS Conversion Branch (supports direct OAR, Both_kidneys = L+R, and
            // computed read-only Liver-GTVs = Liver - overlap(Liver, Union(Targets)))
            // ---------------------------------------------------------------------
            if (isMvs)
            {
                string mvsLeft = leftCompact.Replace(">", string.Empty);
                string mvsRight = rightCompact.Replace(">", string.Empty);

                Match mvsLeftMatch = Regex.Match(mvsLeft, @"^mvs(\d+(?:\.\d+)?)(cgy|gy|cc)$", RegexOptions.IgnoreCase);
                Match mvsRightMatch = Regex.Match(mvsRight, @"^(\d+(?:\.\d+)?)(?:-(\d+(?:\.\d+)?))?(cgy|gy|cc)$", RegexOptions.IgnoreCase);

                if (!mvsLeftMatch.Success || !mvsRightMatch.Success)
                {
                    messages.Add(warningText);
                    return null;
                }

                double mvsLNum = double.Parse(mvsLeftMatch.Groups[1].Value, CultureInfo.InvariantCulture);
                string mvsLUnit = mvsLeftMatch.Groups[2].Value;
                double mvsRNum1 = double.Parse(mvsRightMatch.Groups[1].Value, CultureInfo.InvariantCulture);
                bool mvsHasRange = mvsRightMatch.Groups[2].Success;
                double mvsRNum2 = mvsHasRange ? double.Parse(mvsRightMatch.Groups[2].Value, CultureInfo.InvariantCulture) : mvsRNum1;
                string mvsRUnit = mvsRightMatch.Groups[3].Value;

                bool leftIsVolRightIsDose = IsVolumeCcUnit(mvsLUnit) && IsDoseUnit(mvsRUnit);
                bool leftIsDoseRightIsVol = IsDoseUnit(mvsLUnit) && IsVolumeCcUnit(mvsRUnit);

                if (!leftIsVolRightIsDose && !leftIsDoseRightIsVol)
                {
                    messages.Add(warningText);
                    return null;
                }

                string matchedStructDesc;
                double oarVolCc;
                if (!TryGetOarVolumeCc(activeStructureSet, oarName, liverSubtractTargetNames, out matchedStructDesc, out oarVolCc))
                {
                    messages.Add($"{warningText} (Cannot convert MVS: OAR '{oarName}' not found or empty in active StructureSet)");
                    return null;
                }

                if (leftIsVolRightIsDose)
                {
                    double sparedCc = mvsLNum;
                    double remainingCc = Truncate2Decimals(oarVolCc - sparedCc);
                    if (remainingCc <= 0)
                    {
                        messages.Add($"{warningText} (Cannot convert MVS: {matchedStructDesc} vol {Format2Decimals(oarVolCc)}cc <= spared {Format2Decimals(sparedCc)}cc)");
                        return null;
                    }

                    double idealDoseGy = ConvertDoseToGyOrPercent(Math.Min(mvsRNum1, mvsRNum2), mvsRUnit);
                    double limitDoseGy = ConvertDoseToGyOrPercent(Math.Max(mvsRNum1, mvsRNum2), mvsRUnit);

                    return new ParsedConstraint
                    {
                        EthosType = "DoseVolume",
                        Qualifier = "ShouldBeLessOrEqual",
                        HasVolume = true,
                        VolumeValue = remainingCc,
                        VolumeUnit = "Absolute",
                        HasDose = true,
                        DoseValue = idealDoseGy,
                        DoseUnit = "Absolute",
                        HasVariation = mvsHasRange,
                        VariationVolumeValue = remainingCc,
                        VariationDoseValue = limitDoseGy
                    };
                }
                else
                {
                    double doseGy = ConvertDoseToGyOrPercent(mvsLNum, mvsLUnit);

                    if (!mvsHasRange)
                    {
                        double sparedCc = mvsRNum1;
                        double remainingCc = Truncate2Decimals(oarVolCc - sparedCc);
                        if (remainingCc <= 0)
                        {
                            messages.Add($"{warningText} (Cannot convert MVS: {matchedStructDesc} vol {Format2Decimals(oarVolCc)}cc <= spared {Format2Decimals(sparedCc)}cc)");
                            return null;
                        }

                        return new ParsedConstraint
                        {
                            EthosType = "DoseVolume",
                            Qualifier = "ShouldBeLessOrEqual",
                            HasVolume = true,
                            VolumeValue = remainingCc,
                            VolumeUnit = "Absolute",
                            HasDose = true,
                            DoseValue = doseGy,
                            DoseUnit = "Absolute"
                        };
                    }
                    else
                    {
                        double maxSpared = Math.Max(mvsRNum1, mvsRNum2);
                        double minSpared = Math.Min(mvsRNum1, mvsRNum2);
                        double idealRemCc = Truncate2Decimals(oarVolCc - maxSpared);
                        double varRemCc = Truncate2Decimals(oarVolCc - minSpared);
                        if (idealRemCc <= 0 || varRemCc <= 0)
                        {
                            messages.Add($"{warningText} (Cannot convert MVS range: {matchedStructDesc} vol {Format2Decimals(oarVolCc)}cc <= spared {Format2Decimals(maxSpared)}cc)");
                            return null;
                        }

                        return new ParsedConstraint
                        {
                            EthosType = "VolumeDose",
                            Qualifier = "ShouldBeLessOrEqual",
                            HasVolume = true,
                            VolumeValue = idealRemCc,
                            VolumeUnit = "Absolute",
                            HasDose = true,
                            DoseValue = doseGy,
                            DoseUnit = "Absolute",
                            HasVariation = true,
                            VariationVolumeValue = varRemCc,
                            VariationDoseValue = doseGy
                        };
                    }
                }
            }

            // ---------------------------------------------------------------------
            // Standard FreeText D / V / Max / Mean Branch
            // ---------------------------------------------------------------------
            Match leftMatch = Regex.Match(leftCompact, @"^(d|v)(\d+(?:\.\d+)?)(cgy|gy|cc|%)$", RegexOptions.IgnoreCase);
            Match rightMatch = Regex.Match(rightCompact, @"^(\d+(?:\.\d+)?)(?:-(\d+(?:\.\d+)?))?(cgy|gy|cc|%)$", RegexOptions.IgnoreCase);

            if (!leftMatch.Success || !rightMatch.Success)
            {
                Match singleLeft = Regex.Match(leftCompact, @"^(max|mean)$", RegexOptions.IgnoreCase);
                if (singleLeft.Success && rightMatch.Success)
                {
                    string singleType = singleLeft.Groups[1].Value.ToLowerInvariant();
                    string rUnit = rightMatch.Groups[3].Value;

                    if (!IsDoseUnit(rUnit))
                    {
                        messages.Add(warningText + " (OAR dose must be Gy/cGy for Ethos)");
                        return null;
                    }

                    double rVal1 = double.Parse(rightMatch.Groups[1].Value, CultureInfo.InvariantCulture);
                    bool hasRange = rightMatch.Groups[2].Success;
                    double rVal2 = hasRange ? double.Parse(rightMatch.Groups[2].Value, CultureInfo.InvariantCulture) : rVal1;

                    double idealDoseGy = ConvertDoseToGyOrPercent(Math.Min(rVal1, rVal2), rUnit);
                    double limitDoseGy = ConvertDoseToGyOrPercent(Math.Max(rVal1, rVal2), rUnit);

                    return new ParsedConstraint
                    {
                        EthosType = singleType == "mean" ? "MeanDose" : "MaximumDose",
                        Qualifier = "ShouldBeLessOrEqual",
                        HasVolume = singleType != "mean",
                        VolumeValue = 0,
                        VolumeUnit = "Absolute",
                        HasDose = true,
                        DoseValue = idealDoseGy,
                        DoseUnit = "Absolute",
                        HasVariation = hasRange,
                        VariationVolumeValue = 0,
                        VariationDoseValue = limitDoseGy
                    };
                }

                messages.Add(warningText);
                return null;
            }

            string type = leftMatch.Groups[1].Value.ToUpperInvariant();
            double leftNum = double.Parse(leftMatch.Groups[2].Value, CultureInfo.InvariantCulture);
            string leftUnit = leftMatch.Groups[3].Value;

            double rightNum1 = double.Parse(rightMatch.Groups[1].Value, CultureInfo.InvariantCulture);
            bool hasRightRange = rightMatch.Groups[2].Success;
            double rightNum2 = hasRightRange ? double.Parse(rightMatch.Groups[2].Value, CultureInfo.InvariantCulture) : rightNum1;
            string rightUnit = rightMatch.Groups[3].Value;

            if (type == "V")
            {
                if (!IsDoseUnit(leftUnit))
                {
                    messages.Add(warningText + " (OAR dose must be Gy/cGy for Ethos)");
                    return null;
                }
                if (!IsVolumeCcUnit(rightUnit) && !IsRelativeUnit(rightUnit))
                {
                    messages.Add(warningText);
                    return null;
                }

                double doseGy = ConvertDoseToGyOrPercent(leftNum, leftUnit);
                double idealVol = Truncate2Decimals(Math.Min(rightNum1, rightNum2));
                double limitVol = Truncate2Decimals(Math.Max(rightNum1, rightNum2));

                return new ParsedConstraint
                {
                    EthosType = "VolumeDose",
                    Qualifier = "ShouldBeLessOrEqual",
                    HasVolume = true,
                    VolumeValue = idealVol,
                    VolumeUnit = IsRelativeUnit(rightUnit) ? "Relative" : "Absolute",
                    HasDose = true,
                    DoseValue = doseGy,
                    DoseUnit = "Absolute",
                    HasVariation = hasRightRange,
                    VariationVolumeValue = limitVol,
                    VariationDoseValue = doseGy
                };
            }

            if (type == "D")
            {
                if (!IsVolumeCcUnit(leftUnit))
                {
                    messages.Add(warningText);
                    return null;
                }

                double volCc = Truncate2Decimals(leftNum);

                if (IsDoseUnit(rightUnit))
                {
                    double idealDoseGy = ConvertDoseToGyOrPercent(Math.Min(rightNum1, rightNum2), rightUnit);
                    double limitDoseGy = ConvertDoseToGyOrPercent(Math.Max(rightNum1, rightNum2), rightUnit);

                    return new ParsedConstraint
                    {
                        EthosType = "DoseVolume",
                        Qualifier = "ShouldBeLessOrEqual",
                        HasVolume = true,
                        VolumeValue = volCc,
                        VolumeUnit = "Absolute",
                        HasDose = true,
                        DoseValue = idealDoseGy,
                        DoseUnit = "Absolute",
                        HasVariation = hasRightRange,
                        VariationVolumeValue = volCc,
                        VariationDoseValue = limitDoseGy
                    };
                }

                // D{vol}cc < {percent}%: supported ONLY when Rx has a single dose level (converted to absolute Gy)
                if (IsRelativeUnit(rightUnit))
                {
                    if (distinctRxDoseLevelsGy == null || distinctRxDoseLevelsGy.Count == 0)
                    {
                        messages.Add($"{warningText} (Cannot convert relative '%' OAR dose: Rx has no valid prescribed dose level)");
                        return null;
                    }

                    if (distinctRxDoseLevelsGy.Count > 1)
                    {
                        string levelsText = string.Join(", ", distinctRxDoseLevelsGy.Select(d => Format2Decimals(d) + "Gy"));
                        messages.Add($"{warningText} (Error: Relative '%' OAR dose is not supported when Rx has multiple dose levels: {levelsText})");
                        return null;
                    }

                    double singleRxGy = distinctRxDoseLevelsGy[0];
                    double idealDoseGy = Truncate2Decimals((Math.Min(rightNum1, rightNum2) / 100.0) * singleRxGy);
                    double limitDoseGy = Truncate2Decimals((Math.Max(rightNum1, rightNum2) / 100.0) * singleRxGy);

                    return new ParsedConstraint
                    {
                        EthosType = "DoseVolume",
                        Qualifier = "ShouldBeLessOrEqual",
                        HasVolume = true,
                        VolumeValue = volCc,
                        VolumeUnit = "Absolute",
                        HasDose = true,
                        DoseValue = idealDoseGy,
                        DoseUnit = "Absolute",
                        HasVariation = hasRightRange,
                        VariationVolumeValue = volCc,
                        VariationDoseValue = limitDoseGy
                    };
                }

                messages.Add(warningText);
                return null;
            }

            messages.Add(warningText);
            return null;
        }

        private static Structure FindNonEmptyStructureInSet(StructureSet ss, string name)
        {
            if (ss == null || ss.Structures == null || string.IsNullOrWhiteSpace(name))
                return null;

            string targetKey = CanonicalAliasKey(name);
            List<string> candidateKeys = StructureRegistry.GetMatchingAliasesForKey(targetKey);
            if (!candidateKeys.Contains(targetKey, StringComparer.OrdinalIgnoreCase))
            {
                candidateKeys.Add(targetKey);
            }

            Structure match = ss.Structures.FirstOrDefault(s =>
                s.HasSegment && !s.IsEmpty && !double.IsNaN(s.Volume) && s.Volume > 0 &&
                CanonicalAliasKey(s.Id).Equals(targetKey, StringComparison.OrdinalIgnoreCase));

            if (match == null && candidateKeys.Count > 0)
            {
                match = ss.Structures.FirstOrDefault(s =>
                    s.HasSegment && !s.IsEmpty && !double.IsNaN(s.Volume) && s.Volume > 0 &&
                    candidateKeys.Contains(CanonicalAliasKey(s.Id), StringComparer.OrdinalIgnoreCase));
            }

            return match;
        }

        private static bool StructureExistsNonEmptyInSet(StructureSet ss, string name)
        {
            return FindNonEmptyStructureInSet(ss, name) != null;
        }

        private bool TryGetOarVolumeCc(
            StructureSet ss,
            string oarName,
            List<string> liverSubtractTargetNames,
            out string matchedStructDesc,
            out double volumeCc)
        {
            matchedStructDesc = string.Empty;
            volumeCc = double.NaN;

            if (ss == null || ss.Structures == null)
                return false;

            Structure directMatch = FindNonEmptyStructureInSet(ss, oarName);
            if (directMatch != null)
            {
                matchedStructDesc = directMatch.Id;
                volumeCc = directMatch.Volume;
                return true;
            }

            string targetKey = CanonicalAliasKey(oarName);

            // Fallback 1: Combined kidneys -> sum Kidney_L + Kidney_R volumes
            if (targetKey.Equals("bothkidneys", StringComparison.OrdinalIgnoreCase))
            {
                Structure leftK = FindNonEmptyStructureInSet(ss, "Kidney_L");
                Structure rightK = FindNonEmptyStructureInSet(ss, "Kidney_R");
                if (leftK != null && rightK != null)
                {
                    matchedStructDesc = $"{leftK.Id}+{rightK.Id}";
                    volumeCc = leftK.Volume + rightK.Volume;
                    return true;
                }
            }

            // Fallback 2: Combined lungs -> sum Lung_L + Lung_R volumes
            if (targetKey.Equals("bothlungs", StringComparison.OrdinalIgnoreCase))
            {
                Structure leftL = FindNonEmptyStructureInSet(ss, "Lung_L");
                Structure rightL = FindNonEmptyStructureInSet(ss, "Lung_R");
                if (leftL != null && rightL != null)
                {
                    matchedStructDesc = $"{leftL.Id}+{rightL.Id}";
                    volumeCc = leftL.Volume + rightL.Volume;
                    return true;
                }
            }

            // Fallback 3: LiverEff / Liver-GTVs -> read-only voxel overlap subtraction:
            //   Vol(Liver - Union(Targets)) = Liver.Volume - Vol(Liver ∩ Union(Targets))
            if (targetKey.Equals("liver-gtvs", StringComparison.OrdinalIgnoreCase))
            {
                Structure liver = FindNonEmptyStructureInSet(ss, "Liver");
                if (liver == null)
                    return false;
                return TryComputeOrgansMinusTargetsVolumeCc(ss, new List<Structure> { liver }, liverSubtractTargetNames, out matchedStructDesc, out volumeCc);
            }

            // Fallback 4: LungsEff / Lungs-GTVs -> read-only voxel overlap subtraction:
            //   Uses Both_lungs if contoured, otherwise Lung_L + Lung_R
            if (targetKey.Equals("lungs-gtvs", StringComparison.OrdinalIgnoreCase))
            {
                List<Structure> lungOrgans = new List<Structure>();
                Structure bothLungs = FindNonEmptyStructureInSet(ss, "Both_lungs");
                if (bothLungs != null)
                {
                    lungOrgans.Add(bothLungs);
                }
                else
                {
                    Structure lungL = FindNonEmptyStructureInSet(ss, "Lung_L");
                    Structure lungR = FindNonEmptyStructureInSet(ss, "Lung_R");
                    if (lungL != null && lungR != null)
                    {
                        lungOrgans.Add(lungL);
                        lungOrgans.Add(lungR);
                    }
                }

                if (lungOrgans.Count == 0)
                    return false;

                return TryComputeOrgansMinusTargetsVolumeCc(ss, lungOrgans, liverSubtractTargetNames, out matchedStructDesc, out volumeCc);
            }

            return false;
        }

        // Read-only exact volume calculation for Liver-GTVs / Lungs-GTVs when not contoured in StructureSet:
        // Uses Structure.GetSegmentProfile inside the 3D bounding box intersection of base organ(s) and subtracted targets.
        private bool TryComputeOrgansMinusTargetsVolumeCc(
            StructureSet ss,
            List<Structure> baseOrgans,
            List<string> preferredTargetNames,
            out string description,
            out double effectiveVolCc)
        {
            description = string.Empty;
            effectiveVolCc = double.NaN;

            if (ss == null || ss.Image == null || ss.Structures == null || baseOrgans == null || baseOrgans.Count == 0)
                return false;

            List<Structure> subtractTargets = new List<Structure>();

            if (preferredTargetNames != null && preferredTargetNames.Count > 0)
            {
                foreach (string tName in preferredTargetNames)
                {
                    Structure s = FindNonEmptyStructureInSet(ss, tName);
                    if (s != null && !subtractTargets.Any(x => x.Id.Equals(s.Id, StringComparison.OrdinalIgnoreCase)))
                    {
                        subtractTargets.Add(s);
                    }
                }
            }

            // If Rx target names didn't directly resolve, fall back to all non-empty GTV/ITV/IGTV/CTV in StructureSet
            if (subtractTargets.Count == 0)
            {
                foreach (Structure s in ss.Structures)
                {
                    if (!s.HasSegment || s.IsEmpty || double.IsNaN(s.Volume) || s.Volume <= 0)
                        continue;

                    bool isGtvItvCtv =
                        s.Id.StartsWith("GTV", StringComparison.OrdinalIgnoreCase) ||
                        s.Id.StartsWith("ITV", StringComparison.OrdinalIgnoreCase) ||
                        s.Id.StartsWith("IGTV", StringComparison.OrdinalIgnoreCase) ||
                        s.Id.StartsWith("CTV", StringComparison.OrdinalIgnoreCase) ||
                        s.DicomType.Equals("GTV", StringComparison.OrdinalIgnoreCase) ||
                        s.DicomType.Equals("CTV", StringComparison.OrdinalIgnoreCase);

                    if (isGtvItvCtv && !subtractTargets.Any(x => x.Id.Equals(s.Id, StringComparison.OrdinalIgnoreCase)))
                    {
                        subtractTargets.Add(s);
                    }
                }
            }

            if (subtractTargets.Count == 0)
                return false;

            VMS.TPS.Common.Model.API.Image img = ss.Image;
            if (img.XSize <= 0 || img.YSize <= 0 || img.ZSize <= 0 ||
                img.XRes <= 0 || img.YRes <= 0 || img.ZRes <= 0)
            {
                return false;
            }

            double totalBaseVolCc = 0.0;
            double totalOverlapCc = 0.0;
            foreach (Structure organ in baseOrgans)
            {
                double overlapCc;
                if (!TryComputeOverlapVolumeCc(img, organ, subtractTargets, out overlapCc))
                    return false;
                totalBaseVolCc += organ.Volume;
                totalOverlapCc += overlapCc;
            }

            effectiveVolCc = Math.Max(0.0, totalBaseVolCc - totalOverlapCc);
            string baseList = string.Join("+", baseOrgans.Select(o => o.Id));
            string targetList = string.Join("+", subtractTargets.Select(s => s.Id));
            description = $"{baseList}({Format2Decimals(totalBaseVolCc)}cc)-overlap[{targetList}]({Format2Decimals(totalOverlapCc)}cc)";
            return true;
        }

        private static bool TryComputeOverlapVolumeCc(
            VMS.TPS.Common.Model.API.Image img,
            Structure baseOrgan,
            List<Structure> subtractTargets,
            out double overlapVolumeCc)
        {
            overlapVolumeCc = 0.0;

            Rect3D baseBounds;
            if (!TryGetStructureBounds3D(baseOrgan, img, out baseBounds))
                return false;

            Rect3D unionTargetBounds = Rect3D.Empty;
            foreach (Structure t in subtractTargets)
            {
                Rect3D tb;
                if (TryGetStructureBounds3D(t, img, out tb))
                {
                    unionTargetBounds.Union(tb);
                }
            }

            if (unionTargetBounds.IsEmpty)
            {
                overlapVolumeCc = 0.0;
                return true;
            }

            Rect3D interBounds = Rect3D.Intersect(baseBounds, unionTargetBounds);
            if (interBounds.IsEmpty)
            {
                overlapVolumeCc = 0.0;
                return true;
            }

            // Project the 8 corners of the intersection Rect3D onto image voxel axes
            int xMin = img.XSize - 1, xMax = 0;
            int yMin = img.YSize - 1, yMax = 0;
            int zMin = img.ZSize - 1, zMax = 0;

            double[] xs = new[] { interBounds.X, interBounds.X + interBounds.SizeX };
            double[] ys = new[] { interBounds.Y, interBounds.Y + interBounds.SizeY };
            double[] zs = new[] { interBounds.Z, interBounds.Z + interBounds.SizeZ };

            foreach (double cx in xs)
            {
                foreach (double cy in ys)
                {
                    foreach (double cz in zs)
                    {
                        VVector rel = new VVector(cx, cy, cz) - img.Origin;
                        int ix = (int)Math.Floor(rel.ScalarProduct(img.XDirection) / img.XRes);
                        int iy = (int)Math.Floor(rel.ScalarProduct(img.YDirection) / img.YRes);
                        int iz = (int)Math.Floor(rel.ScalarProduct(img.ZDirection) / img.ZRes);

                        if (ix < xMin) xMin = ix;
                        if (ix + 1 > xMax) xMax = ix + 1;
                        if (iy < yMin) yMin = iy;
                        if (iy + 1 > yMax) yMax = iy + 1;
                        if (iz < zMin) zMin = iz;
                        if (iz + 1 > zMax) zMax = iz + 1;
                    }
                }
            }

            // Pad by 1 voxel and clamp to image dimensions
            xMin = Math.Max(0, xMin - 1);
            xMax = Math.Min(img.XSize - 1, xMax + 1);
            yMin = Math.Max(0, yMin - 1);
            yMax = Math.Min(img.YSize - 1, yMax + 1);
            zMin = Math.Max(0, zMin - 1);
            zMax = Math.Min(img.ZSize - 1, zMax + 1);

            if (xMin > xMax || yMin > yMax || zMin > zMax)
            {
                overlapVolumeCc = 0.0;
                return true;
            }

            int nx = xMax - xMin + 1;
            BitArray baseBuffer = new BitArray(nx);
            BitArray targetBuffer = new BitArray(nx);
            bool[] hitFlags = new bool[nx];
            long overlapVoxelCount = 0;

            for (int z = zMin; z <= zMax; z++)
            {
                VVector zOffset = img.ZDirection * (z * img.ZRes);

                for (int y = yMin; y <= yMax; y++)
                {
                    VVector yzOrigin = img.Origin + img.YDirection * (y * img.YRes) + zOffset;
                    VVector start = yzOrigin + img.XDirection * (xMin * img.XRes);

                    if (nx == 1)
                    {
                        if (baseOrgan.IsPointInsideSegment(start) &&
                            subtractTargets.Any(t => t.IsPointInsideSegment(start)))
                        {
                            overlapVoxelCount++;
                        }
                        continue;
                    }

                    VVector stop = yzOrigin + img.XDirection * (xMax * img.XRes);
                    SegmentProfile baseProfile = baseOrgan.GetSegmentProfile(start, stop, baseBuffer);

                    bool anyInBase = false;
                    for (int i = 0; i < nx; i++)
                    {
                        hitFlags[i] = false;
                        if (baseProfile[i].Value)
                        {
                            anyInBase = true;
                        }
                    }

                    if (!anyInBase)
                        continue;

                    foreach (Structure t in subtractTargets)
                    {
                        SegmentProfile tProfile = t.GetSegmentProfile(start, stop, targetBuffer);
                        for (int i = 0; i < nx; i++)
                        {
                            if (!hitFlags[i] && baseProfile[i].Value && tProfile[i].Value)
                            {
                                hitFlags[i] = true;
                                overlapVoxelCount++;
                            }
                        }
                    }
                }
            }

            double voxelVolumeCc = (img.XRes * img.YRes * img.ZRes) / 1000.0;
            overlapVolumeCc = overlapVoxelCount * voxelVolumeCc;
            return true;
        }

        private static bool TryGetStructureBounds3D(Structure s, VMS.TPS.Common.Model.API.Image img, out Rect3D bounds)
        {
            bounds = Rect3D.Empty;
            if (s == null || !s.HasSegment || s.IsEmpty)
                return false;

            if (s.MeshGeometry != null && !s.MeshGeometry.Bounds.IsEmpty)
            {
                bounds = s.MeshGeometry.Bounds;
                return true;
            }

            // Fallback: scan contours across image planes if MeshGeometry is unavailable
            double minX = double.MaxValue, minY = double.MaxValue, minZ = double.MaxValue;
            double maxX = double.MinValue, maxY = double.MinValue, maxZ = double.MinValue;
            bool foundPoint = false;

            for (int z = 0; z < img.ZSize; z++)
            {
                VVector[][] contours = s.GetContoursOnImagePlane(z);
                if (contours == null || contours.Length == 0)
                    continue;

                foreach (VVector[] contour in contours)
                {
                    if (contour == null) continue;
                    foreach (VVector pt in contour)
                    {
                        foundPoint = true;
                        if (pt.x < minX) minX = pt.x;
                        if (pt.x > maxX) maxX = pt.x;
                        if (pt.y < minY) minY = pt.y;
                        if (pt.y > maxY) maxY = pt.y;
                        if (pt.z < minZ) minZ = pt.z;
                        if (pt.z > maxZ) maxZ = pt.z;
                    }
                }
            }

            if (!foundPoint)
                return false;

            bounds = new Rect3D(
                minX,
                minY,
                minZ,
                Math.Max(1e-3, maxX - minX),
                Math.Max(1e-3, maxY - minY),
                Math.Max(1e-3, maxZ - minZ));
            return true;
        }

        #endregion

        #region 6B. Objective Bounds Validation & XML Goal Builders

        private static bool ValidateEthosObjectiveBounds(string structureName, ParsedConstraint pc, List<string> messages)
        {
            if (pc == null)
                return false;

            if (pc.HasDose)
            {
                if (double.IsNaN(pc.DoseValue) || pc.DoseValue <= 0)
                {
                    messages.Add($"[{structureName}] -> Skipped {pc.EthosType} objective with invalid Dose = {Format2Decimals(pc.DoseValue)} ({pc.DoseUnit}); Ethos requires Dose > 0.");
                    return false;
                }

                if (pc.HasVariation && (double.IsNaN(pc.VariationDoseValue) || pc.VariationDoseValue <= 0))
                {
                    messages.Add($"[{structureName}] -> Skipped {pc.EthosType} objective with invalid AcceptableVariation Dose = {Format2Decimals(pc.VariationDoseValue)} ({pc.DoseUnit}); Ethos requires Dose > 0.");
                    return false;
                }

                if (string.Equals(pc.DoseUnit, "Absolute", StringComparison.OrdinalIgnoreCase))
                {
                    if (pc.DoseValue > MaxEthosAbsoluteDoseGy || (pc.HasVariation && pc.VariationDoseValue > MaxEthosAbsoluteDoseGy))
                    {
                        double badVal = pc.DoseValue > MaxEthosAbsoluteDoseGy ? pc.DoseValue : pc.VariationDoseValue;
                        messages.Add($"[{structureName}] -> Skipped {pc.EthosType} objective: Absolute dose {Format2Decimals(badVal)} Gy exceeds Ethos limit ({MaxEthosAbsoluteDoseGy:0} Gy). Please verify Gy vs cGy in Rx.");
                        return false;
                    }
                }
            }

            if (pc.HasVolume && (pc.EthosType == "DoseVolume" || pc.EthosType == "VolumeDose"))
            {
                if (double.IsNaN(pc.VolumeValue) || pc.VolumeValue <= 0)
                {
                    messages.Add($"[{structureName}] -> Skipped {pc.EthosType} objective with invalid Volume = {Format2Decimals(pc.VolumeValue)} ({pc.VolumeUnit}); Ethos requires Volume > 0.");
                    return false;
                }

                if (pc.HasVariation && (double.IsNaN(pc.VariationVolumeValue) || pc.VariationVolumeValue <= 0))
                {
                    messages.Add($"[{structureName}] -> Skipped {pc.EthosType} objective with invalid AcceptableVariation Volume = {Format2Decimals(pc.VariationVolumeValue)} ({pc.VolumeUnit}); Ethos requires Volume > 0.");
                    return false;
                }

                if (string.Equals(pc.VolumeUnit, "Relative", StringComparison.OrdinalIgnoreCase) &&
                    (pc.VolumeValue > 100.0 || (pc.HasVariation && pc.VariationVolumeValue > 100.0)))
                {
                    messages.Add($"[{structureName}] -> Skipped {pc.EthosType} objective with Relative Volume > 100%.");
                    return false;
                }
            }

            return true;
        }

        private XElement BuildObjectiveXml(string structureIdOrNull, ParsedConstraint pc, int? priority, Dictionary<int, int> priorityCounters)
        {
            XElement objEl = new XElement("Objective");
            if (!string.IsNullOrEmpty(structureIdOrNull))
            {
                objEl.Add(new XElement("StructureId", structureIdOrNull));
            }

            objEl.Add(BuildGoalElement("ClinicalGoal", pc.EthosType, pc.Qualifier, pc.HasVolume, pc.VolumeValue, pc.VolumeUnit, pc.HasDose, pc.DoseValue, pc.DoseUnit));

            if (pc.HasVariation)
            {
                string varQual = !string.IsNullOrEmpty(pc.VariationQualifier) ? pc.VariationQualifier : pc.Qualifier;
                objEl.Add(BuildGoalElement("AcceptableVariation", pc.EthosType, varQual, pc.HasVolume, pc.VariationVolumeValue, pc.VolumeUnit, pc.HasDose, pc.VariationDoseValue, pc.DoseUnit));
            }

            if (priority.HasValue && priority.Value >= 1 && priority.Value <= 4)
            {
                priorityCounters[priority.Value]++;
                objEl.Add(new XElement("Priority", priority.Value.ToString(CultureInfo.InvariantCulture)));
                objEl.Add(new XElement("PriorityWithinGroup", priorityCounters[priority.Value].ToString(CultureInfo.InvariantCulture)));
            }

            return objEl;
        }

        private XElement BuildGoalElement(
            string tagName,
            string ethosType,
            string qualifier,
            bool hasVolume,
            double volValue,
            string volUnit,
            bool hasDose,
            double doseValue,
            string doseUnit)
        {
            XElement goalEl = new XElement(tagName,
                new XElement("Type", ethosType),
                new XElement("Qualifier", qualifier));

            if (hasVolume)
            {
                goalEl.Add(new XElement("Volume",
                    new XElement("Value", Format2Decimals(volValue)),
                    new XElement("Unit", volUnit)));
            }

            if (hasDose)
            {
                goalEl.Add(new XElement("Dose",
                    new XElement("Value", Format2Decimals(doseValue)),
                    new XElement("Unit", doseUnit)));
            }

            return goalEl;
        }

        private static string BuildConstraintSignature(string xmlStructId, ParsedConstraint pc)
        {
            return string.Format(
                CultureInfo.InvariantCulture,
                "{0}|{1}|{2}|{3}:{4}|{5}:{6}|{7}:{8}:{9}",
                xmlStructId,
                pc.EthosType,
                pc.Qualifier,
                pc.HasVolume ? Format2Decimals(pc.VolumeValue) : "",
                pc.VolumeUnit ?? "",
                pc.HasDose ? Format2Decimals(pc.DoseValue) : "",
                pc.DoseUnit ?? "",
                pc.HasVariation,
                pc.HasVariation ? Format2Decimals(pc.VariationVolumeValue) : "",
                pc.HasVariation ? Format2Decimals(pc.VariationDoseValue) : "");
        }

        #endregion
    }
}
