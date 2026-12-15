// ==============================================================================
// Rx2EthosAdaptive.Catalog.cs — Copyright (c) 2026 Xueyan Lu (MIT License)
// DISCLAIMER: Provided "AS IS" without warranty of any kind. Not a medical device.
// Users assume sole responsibility for testing, validation, and independent
// verification prior to clinical use. The author assumes no responsibility or
// liability for any clinical error. See Rx2EthosAdaptive.cs and LICENSE for details.
// ==============================================================================
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using VMS.TPS.Common.Model.Types;

namespace VMS.TPS
{
    public partial class Script
    {
        #region 8. Structure Registry, Verified Ethos Code Catalog & Color Pool

        private enum EthosCategory
        {
            OAR,
            Target,
            ControlRegion
        }

        private class EthosStructureEntry
        {
            public string XmlId;              // OAR1, Target1, ControlRegion1
            public EthosCategory Category;
            public string Name;
            public string Code;
            public string Schema;
            public string SchemaVersion;
            public string Meaning;
            public uint ColorArgb;
            public bool HasFixedColor;
            public XElement ArithmeticRoot;
        }

        private class CodeDefinition
        {
            public string Code;
            public string Schema;
            public string SchemaVersion;
            public string Meaning;

            public CodeDefinition(string code, string schema, string schemaVersion, string meaning)
            {
                Code = code;
                Schema = schema;
                SchemaVersion = schemaVersion;
                Meaning = meaning;
            }
        }

        private class StructureRegistry
        {
            private readonly List<EthosStructureEntry> _all = new List<EthosStructureEntry>();
            private int _oarCounter = 0;
            private int _targetCounter = 0;
            private int _controlCounter = 0;

            // Verified ControlRegion special codes (from attached Ethos XMLs)
            private static readonly CodeDefinition GenericHealthyTissue =
                new CodeDefinition("HealthyTissue", "99VMS_STRUCTCODE", "1.0", "Generic healthy tissue");
            private static readonly CodeDefinition PacemakerCode =
                new CodeDefinition("A-11100", "SRT", "", "Pacemaker");
            private static readonly CodeDefinition MarkersCode =
                new CodeDefinition("RID49905", "RADLEX", "", "Markers");
            private static readonly CodeDefinition UnidentifiedStructureCode =
                new CodeDefinition("NormalTissue", "99VMS_STRUCTCODE", "1.0", "Unidentified structure");
            private static readonly CodeDefinition BowelBagCode =
                new CodeDefinition("R-FE3B6", "SRT", "", "Bowel bag");

            // Only these 4 Ethos codes may appear more than once in an Ethos XML
            private static readonly HashSet<string> MultiInstanceCodeKeys = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
            {
                "99VMS_STRUCTCODE|HealthyTissue",
                "SRT|A-11100",
                "99VMS_STRUCTCODE|NormalTissue",
                "RADLEX|RID49905"
            };

            // Ethos built-in composite OARs whose derivation settings cannot be modified in XML
            private static readonly HashSet<string> BuiltInDerivedOarCodeKeys = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
            {
                "FMA|264815",                  // Both kidneys
                "FMA|68877",                   // Both lungs
                "FMA|320436",                  // Both parotids
                "FMA|268893",                  // Both breasts
                "99VMS_STRUCTCODE|Femurs",     // Set of femurs
                "99VMS_STRUCTCODE|275020_Both",// Hippocampi
                "99VMS_STRUCTCODE|60201_Both"  // Cochleas
            };

            // Complete verified Ethos OAR catalog (93 OAR codes; Ethos XML takes precedence; Femur head & neck 32843/32842 ONLY)
            private static readonly Dictionary<string, CodeDefinition> VerifiedOarCatalog = BuildVerifiedOarCatalog();

            // Fixed colors specified by user (every Planning target volume uses Magenta 4294902015)
            private static readonly Dictionary<string, uint> FixedColorByMeaning = new Dictionary<string, uint>(StringComparer.OrdinalIgnoreCase)
            {
                { "Gross tumor volume",     4294901760u },
                { "Internal target volume", 4294901760u },
                { "Clinical target volume", 4294934528u },
                { "Planning target volume", 4294902015u },
                { "Liver",                  4278255360u },
                { "Stomach",                4278255615u },
                { "Spinal cord",            4280929327u },
                { "Spinal canal",           4280929327u },
                { "Bowel",                  4286595136u },
                { "Large bowel",            4286595136u },
                { "Small bowel",            4286595136u },
                { "Duodenum",               4294967040u }
            };

            private const uint ContourRingFixedColor = 4294934720u;

            // Color pool (includes fixed OAR colors so unused ones can be randomly assigned to other OARs)
            private static readonly uint[] MasterColorPool = new uint[]
            {
                4278255360u, // Liver
                4278255615u, // Stomach
                4280929327u, // Spinal cord / Spinal canal
                4286595136u, // Bowel / Large bowel / Small bowel
                4294967040u, // Duodenum
                4294934720u, // ContourRing
                4278190335u,
                4278223103u,
                4278255488u,
                4280888780u,
                4280902092u,
                4280914636u,
                4280918732u,
                4280923852u,
                4280929324u,
                4280929344u,
                4280929353u,
                4280929354u,
                4280929420u,
                4280929468u,
                4280929481u,
                4281257001u,
                4283943977u,
                4284271657u,
                4284337193u,
                4284623308u,
                4285123625u,
                4285910057u,
                4286458316u,
                4286578688u,
                4286578943u,
                4286611648u,
                4286644096u,
                4287572428u,
                4288334889u,
                4288990249u,
                4289276364u,
                4291439052u,
                4291569976u,
                4291569982u,
                4291570011u,
                4291570066u,
                4291570075u,
                4291570086u,
                4291571753u,
                4291577385u,
                4291581481u,
                4291584809u,
                4291585833u,
                4291591721u,
                4291594793u,
                4291595305u,
                4291598121u,
                4291598633u,
                4291600681u,
                4291601705u,
                4291605545u
            };

            public static string GetCodeKey(CodeDefinition def)
            {
                return $"{def.Schema}|{def.Code}";
            }

            public static bool IsMultiInstanceAllowed(CodeDefinition def)
            {
                if (def == null)
                    return false;
                return MultiInstanceCodeKeys.Contains(GetCodeKey(def));
            }

            public static bool IsBuiltInEthosDerivedOar(EthosStructureEntry entry)
            {
                if (entry == null)
                    return false;
                return BuiltInDerivedOarCodeKeys.Contains($"{entry.Schema}|{entry.Code}");
            }

            public static bool TryResolveSpecialControlRegion(string cleanName, out CodeDefinition codeDef)
            {
                codeDef = null;
                if (string.IsNullOrWhiteSpace(cleanName))
                    return false;

                // PRVs / formula-derived names always stay GenericHealthyTissue
                if (IsFormulaDerivableName(cleanName))
                    return false;

                if (cleanName.IndexOf("pacemaker", StringComparison.OrdinalIgnoreCase) >= 0)
                {
                    codeDef = PacemakerCode;
                    return true;
                }

                if (cleanName.IndexOf("marker", StringComparison.OrdinalIgnoreCase) >= 0 ||
                    cleanName.IndexOf("fiducial", StringComparison.OrdinalIgnoreCase) >= 0)
                {
                    codeDef = MarkersCode;
                    return true;
                }

                string key = NormalizeKey(cleanName);
                if (key.Equals("bowelbag", StringComparison.OrdinalIgnoreCase))
                {
                    codeDef = BowelBagCode;
                    return true;
                }

                if (key.Equals("unidentifiedstructure", StringComparison.OrdinalIgnoreCase))
                {
                    codeDef = UnidentifiedStructureCode;
                    return true;
                }

                return false;
            }

            public static CodeDefinition PreviewCodeForName(
                string rawName,
                bool isFromOarList,
                bool isFormulaDerived,
                out EthosCategory finalCategory)
            {
                string cleanName = NormalizeStructureName(rawName);
                EthosCategory requested = InferCategoryForName(cleanName, isFromOarList);

                if (requested == EthosCategory.Target)
                {
                    finalCategory = EthosCategory.Target;
                    return ResolveTargetCode(cleanName);
                }

                if (isFormulaDerived)
                {
                    finalCategory = EthosCategory.ControlRegion;
                    return GenericHealthyTissue;
                }

                CodeDefinition specialCr;
                if (TryResolveSpecialControlRegion(cleanName, out specialCr))
                {
                    finalCategory = EthosCategory.ControlRegion;
                    return specialCr;
                }

                if (requested == EthosCategory.ControlRegion)
                {
                    finalCategory = EthosCategory.ControlRegion;
                    return GenericHealthyTissue;
                }

                CodeDefinition verified;
                if (VerifiedOarCatalog.TryGetValue(CanonicalAliasKey(cleanName), out verified))
                {
                    finalCategory = EthosCategory.OAR;
                    return verified;
                }

                finalCategory = EthosCategory.ControlRegion;
                return GenericHealthyTissue;
            }

            public static List<string> GetMatchingAliasesForKey(string canonicalKey)
            {
                List<string> aliases = new List<string>();
                CodeDefinition def;
                if (!VerifiedOarCatalog.TryGetValue(canonicalKey, out def))
                    return aliases;

                foreach (KeyValuePair<string, CodeDefinition> kv in VerifiedOarCatalog)
                {
                    if (kv.Value.Code == def.Code && kv.Value.Schema == def.Schema)
                    {
                        aliases.Add(kv.Key);
                    }
                }
                return aliases;
            }

            public EthosStructureEntry FindByName(string name)
            {
                string canonical = CanonicalAliasKey(name);
                return _all.FirstOrDefault(s => CanonicalAliasKey(s.Name).Equals(canonical, StringComparison.OrdinalIgnoreCase));
            }

            public EthosStructureEntry FindByXmlId(string xmlId)
            {
                if (string.IsNullOrEmpty(xmlId))
                    return null;
                return _all.FirstOrDefault(s => s.XmlId.Equals(xmlId, StringComparison.OrdinalIgnoreCase));
            }

            public EthosStructureEntry FindByCode(string schema, string code)
            {
                if (string.IsNullOrEmpty(schema) || string.IsNullOrEmpty(code))
                    return null;
                return _all.FirstOrDefault(s =>
                    s.Schema.Equals(schema, StringComparison.OrdinalIgnoreCase) &&
                    s.Code.Equals(code, StringComparison.OrdinalIgnoreCase));
            }

            public EthosStructureEntry GetOrRegister(
                string name,
                EthosCategory requestedCategory,
                bool isFormulaDerived,
                List<string> messages)
            {
                string cleanName = NormalizeStructureName(name);
                if (IsChbtAliasKey(NormalizeKey(cleanName)))
                {
                    cleanName = "CHBT";
                }
                EthosStructureEntry existing = FindByName(cleanName);
                if (existing != null)
                    return existing;

                EthosCategory finalCategory;
                CodeDefinition codeDef;

                if (requestedCategory == EthosCategory.Target)
                {
                    finalCategory = EthosCategory.Target;
                    codeDef = ResolveTargetCode(cleanName);
                }
                else if (isFormulaDerived)
                {
                    // Formula-derived non-target structures always use GenericHealthyTissue
                    finalCategory = EthosCategory.ControlRegion;
                    codeDef = GenericHealthyTissue;
                }
                else
                {
                    CodeDefinition specialCr;
                    if (TryResolveSpecialControlRegion(cleanName, out specialCr))
                    {
                        finalCategory = EthosCategory.ControlRegion;
                        codeDef = specialCr;
                    }
                    else if (requestedCategory == EthosCategory.ControlRegion)
                    {
                        finalCategory = EthosCategory.ControlRegion;
                        codeDef = GenericHealthyTissue;
                    }
                    else
                    {
                        CodeDefinition verified;
                        if (VerifiedOarCatalog.TryGetValue(CanonicalAliasKey(cleanName), out verified))
                        {
                            finalCategory = EthosCategory.OAR;
                            codeDef = verified;
                        }
                        else
                        {
                            finalCategory = EthosCategory.ControlRegion;
                            codeDef = GenericHealthyTissue;
                            if (messages != null)
                            {
                                messages.Add($"[{cleanName}] -> Not in verified Ethos OAR catalog; use Generic healthy tissue instead");
                            }
                        }
                    }
                }

                // Hard Ethos import-safety guard: never emit two structures sharing a single-instance OAR/ControlRegion code
                if (finalCategory != EthosCategory.Target && !IsMultiInstanceAllowed(codeDef))
                {
                    EthosStructureEntry existingByCode = FindByCode(codeDef.Schema, codeDef.Code);
                    if (existingByCode != null)
                    {
                        return existingByCode;
                    }
                }

                string xmlId;
                if (finalCategory == EthosCategory.OAR)
                    xmlId = "OAR" + (++_oarCounter).ToString(CultureInfo.InvariantCulture);
                else if (finalCategory == EthosCategory.Target)
                    xmlId = "Target" + (++_targetCounter).ToString(CultureInfo.InvariantCulture);
                else
                    xmlId = "ControlRegion" + (++_controlCounter).ToString(CultureInfo.InvariantCulture);

                EthosStructureEntry entry = new EthosStructureEntry
                {
                    XmlId = xmlId,
                    Category = finalCategory,
                    Name = cleanName,
                    Code = codeDef.Code,
                    Schema = codeDef.Schema,
                    SchemaVersion = codeDef.SchemaVersion,
                    Meaning = codeDef.Meaning
                };

                // For Ethos built-in composite OARs, automatically ensure both Left and Right component OARs
                // are also present in <OARs> (3 organs total: Left, Right, and Composite).
                if (finalCategory == EthosCategory.OAR && IsBuiltInEthosDerivedOar(entry))
                {
                    PairedOrganSpec pairSpec = FindPairedOrganByCompositeCode(entry.Schema, entry.Code);
                    if (pairSpec != null)
                    {
                        GetOrRegister(pairSpec.LeftName, EthosCategory.OAR, isFormulaDerived: false, messages: messages);
                        GetOrRegister(pairSpec.RightName, EthosCategory.OAR, isFormulaDerived: false, messages: messages);
                    }
                }

                _all.Add(entry);
                return entry;
            }

            public void AssignColors()
            {
                HashSet<uint> usedColors = new HashSet<uint>();

                foreach (EthosStructureEntry s in _all)
                {
                    if (NormalizeKey(s.Name).Equals("contourring", StringComparison.OrdinalIgnoreCase))
                    {
                        s.ColorArgb = ContourRingFixedColor;
                        s.HasFixedColor = true;
                        usedColors.Add(s.ColorArgb);
                        continue;
                    }

                    uint fixedColor;
                    if (FixedColorByMeaning.TryGetValue(s.Meaning, out fixedColor))
                    {
                        s.ColorArgb = fixedColor;
                        s.HasFixedColor = true;
                        usedColors.Add(s.ColorArgb);
                    }
                }

                List<uint> availablePool = MasterColorPool
                    .Distinct()
                    .Where(c => !usedColors.Contains(c))
                    .ToList();

                Random rng = new Random(Guid.NewGuid().GetHashCode());
                for (int i = availablePool.Count - 1; i > 0; i--)
                {
                    int j = rng.Next(i + 1);
                    uint swap = availablePool[i];
                    availablePool[i] = availablePool[j];
                    availablePool[j] = swap;
                }

                int poolIdx = 0;

                foreach (EthosStructureEntry s in _all)
                {
                    if (s.HasFixedColor)
                        continue;

                    if (poolIdx < availablePool.Count)
                    {
                        s.ColorArgb = availablePool[poolIdx++];
                    }
                    else
                    {
                        uint generated;
                        int attempts = 0;
                        do
                        {
                            byte r = (byte)rng.Next(60, 240);
                            byte g = (byte)rng.Next(60, 240);
                            byte b = (byte)rng.Next(60, 240);
                            generated = (255u << 24) | ((uint)r << 16) | ((uint)g << 8) | b;
                            attempts++;
                        } while (usedColors.Contains(generated) && attempts < 20);

                        s.ColorArgb = generated;
                    }

                    usedColors.Add(s.ColorArgb);
                }
            }

            public IEnumerable<EthosStructureEntry> GetByCategory(EthosCategory cat)
            {
                return _all.Where(s => s.Category == cat);
            }

            public List<EthosStructureEntry> GetGtvGroupMembers(List<string> messages)
            {
                List<EthosStructureEntry> gtvAndItv = _all.Where(s =>
                    s.Category == EthosCategory.Target &&
                    (s.Name.StartsWith("GTV", StringComparison.OrdinalIgnoreCase) ||
                     s.Name.StartsWith("ITV", StringComparison.OrdinalIgnoreCase) ||
                     s.Name.StartsWith("IGTV", StringComparison.OrdinalIgnoreCase))).ToList();

                if (gtvAndItv.Count > 0)
                {
                    return gtvAndItv;
                }

                List<EthosStructureEntry> ctvs = _all.Where(s =>
                    s.Category == EthosCategory.Target &&
                    s.Name.StartsWith("CTV", StringComparison.OrdinalIgnoreCase)).ToList();

                return ctvs;
            }

            public List<EthosStructureEntry> GetGroupMembers(string macroUpper)
            {
                if (macroUpper == "TARGETS")
                {
                    return _all.Where(s => s.Category == EthosCategory.Target).ToList();
                }
                if (macroUpper == "PTVS")
                {
                    return _all.Where(s => s.Category == EthosCategory.Target &&
                        s.Name.StartsWith("PTV", StringComparison.OrdinalIgnoreCase)).ToList();
                }
                if (macroUpper == "CTVS")
                {
                    return _all.Where(s => s.Category == EthosCategory.Target &&
                        s.Name.StartsWith("CTV", StringComparison.OrdinalIgnoreCase)).ToList();
                }
                if (macroUpper == "ITVS")
                {
                    return _all.Where(s => s.Category == EthosCategory.Target &&
                        (s.Name.StartsWith("ITV", StringComparison.OrdinalIgnoreCase) ||
                         s.Name.StartsWith("IGTV", StringComparison.OrdinalIgnoreCase))).ToList();
                }
                return new List<EthosStructureEntry>();
            }

            private static CodeDefinition ResolveTargetCode(string name)
            {
                if (name.StartsWith("GTV", StringComparison.OrdinalIgnoreCase))
                    return new CodeDefinition("R-429E0", "SRT", "", "Gross tumor volume");
                if (name.StartsWith("CTV", StringComparison.OrdinalIgnoreCase))
                    return new CodeDefinition("R-429EB", "SRT", "", "Clinical target volume");
                if (name.StartsWith("ITV", StringComparison.OrdinalIgnoreCase) || name.StartsWith("IGTV", StringComparison.OrdinalIgnoreCase))
                    return new CodeDefinition("ITV", "99VMS_STRUCTCODE", "1.0", "Internal target volume");
                return new CodeDefinition("R-429EC", "SRT", "", "Planning target volume");
            }

            private static Dictionary<string, CodeDefinition> BuildVerifiedOarCatalog()
            {
                Dictionary<string, CodeDefinition> map = new Dictionary<string, CodeDefinition>(StringComparer.OrdinalIgnoreCase);

                Action<string, CodeDefinition> registerDerivedIfFree = (derivedAlias, def) =>
                {
                    string derivedKey = CanonicalAliasKey(derivedAlias);
                    if (!string.IsNullOrEmpty(derivedKey) && !map.ContainsKey(derivedKey))
                    {
                        map[derivedKey] = def;
                    }
                };

                Action<CodeDefinition, string[]> add = (def, aliases) =>
                {
                    foreach (string alias in aliases)
                    {
                        map[CanonicalAliasKey(alias)] = def;
                    }

                    // Automatically support Rt/Lt laterality aliases for all Left/Right OARs
                    // (e.g., Rt Kidney, Kidney Rt, Lt Kidney, Kidney Lt, Rt Lung, Lung Rt, etc.)
                    foreach (string alias in aliases)
                    {
                        if (Regex.IsMatch(alias, @"\bLeft\b", RegexOptions.IgnoreCase))
                        {
                            registerDerivedIfFree(Regex.Replace(alias, @"\bLeft\b", "Lt", RegexOptions.IgnoreCase), def);
                        }
                        if (Regex.IsMatch(alias, @"\bRight\b", RegexOptions.IgnoreCase))
                        {
                            registerDerivedIfFree(Regex.Replace(alias, @"\bRight\b", "Rt", RegexOptions.IgnoreCase), def);
                        }
                        if (alias.EndsWith("_L", StringComparison.OrdinalIgnoreCase) && alias.Length > 2)
                        {
                            string stem = alias.Substring(0, alias.Length - 2);
                            registerDerivedIfFree(stem + "_Lt", def);
                            registerDerivedIfFree("Lt_" + stem, def);
                        }
                        if (alias.EndsWith("_R", StringComparison.OrdinalIgnoreCase) && alias.Length > 2)
                        {
                            string stem = alias.Substring(0, alias.Length - 2);
                            registerDerivedIfFree(stem + "_Rt", def);
                            registerDerivedIfFree("Rt_" + stem, def);
                        }
                    }
                };

                // --- Body & Bone ---
                add(new CodeDefinition("5018", "FMA", "3.2", "Bones"), new[] { "Bones", "Bone", "Bone organ" });
                add(new CodeDefinition("16580", "FMA", "3.2", "Bony pelvis"), new[] { "Pelvic Bones", "PelvicBones", "Bony pelvis", "BonyPelvis" });

                // --- Head & Neck ---
                add(new CodeDefinition("50801", "FMA", "3.2", "Brain"), new[] { "Brain" });
                add(new CodeDefinition("79876", "FMA", "3.2", "Brainstem"), new[] { "Brainstem", "BrainStem", "Brain stem" });
                add(new CodeDefinition("12515", "FMA", "3.2", "Left eyeball"), new[] { "Eye_L", "EyeL", "Eye left", "Left eye", "Eye Globe Left", "Left eyeball", "Eyeball_L" });
                add(new CodeDefinition("12514", "FMA", "3.2", "Right eyeball"), new[] { "Eye_R", "EyeR", "Eye right", "Right eye", "Eye Globe Right", "Right eyeball", "Eyeball_R" });
                add(new CodeDefinition("59103", "FMA", "3.2", "Left lacrimal gland"), new[] { "Lacrimal_L", "LacrimalL", "Lacrimal left", "Left lacrimal", "Lacrimal Gland Left", "Left lacrimal gland", "Glnd_Lacrimal_L" });
                add(new CodeDefinition("59102", "FMA", "3.2", "Right lacrimal gland"), new[] { "Lacrimal_R", "LacrimalR", "Lacrimal right", "Right lacrimal", "Lacrimal Gland Right", "Right lacrimal gland", "Glnd_Lacrimal_R" });
                add(new CodeDefinition("58243", "FMA", "3.2", "Left lens"), new[] { "Lens_L", "LensL", "Lens left", "Left lens" });
                add(new CodeDefinition("58242", "FMA", "3.2", "Right lens"), new[] { "Lens_R", "LensR", "Lens right", "Right lens" });
                add(new CodeDefinition("62045", "FMA", "3.2", "Optic chiasm"), new[] { "Optic Chiasm", "OpticChiasm", "Chiasm" });
                add(new CodeDefinition("50878", "FMA", "3.2", "Left optic nerve"), new[] { "OpticNerve_L", "OpticNerveL", "Optic Nerve Left", "Left optic nerve", "OpticNrv_L" });
                add(new CodeDefinition("50875", "FMA", "3.2", "Right optic nerve"), new[] { "OpticNerve_R", "OpticNerveR", "Optic Nerve Right", "Right optic nerve", "OpticNrv_R" });
                add(new CodeDefinition("60203", "FMA", "3.2", "Left cochlea"), new[] { "Cochlea_L", "CochleaL", "Cochlea left", "Left cochlea" });
                add(new CodeDefinition("60202", "FMA", "3.2", "Right cochlea"), new[] { "Cochlea_R", "CochleaR", "Cochlea right", "Right cochlea" });
                add(new CodeDefinition("60201_Both", "99VMS_STRUCTCODE", "1.0", "Cochleas"), new[] { "Cochleas", "Both cochleas", "Both_cochleas", "Both cochlea", "Both_cochlea" });
                add(new CodeDefinition("275024", "FMA", "3.2", "Hippocampus left"), new[] { "Hippocampus_L", "HippocampusL", "Hippocampus left", "Left hippocampus" });
                add(new CodeDefinition("275022", "FMA", "3.2", "Hippocampus right"), new[] { "Hippocampus_R", "HippocampusR", "Hippocampus right", "Right hippocampus" });
                add(new CodeDefinition("275020_Both", "99VMS_STRUCTCODE", "1.0", "Hippocampi"), new[] { "Hippocampi", "Hippocampuses", "Both hippocampi", "Both_hippocampi", "Both hippocampus", "Both_hippocampus" });
                add(new CodeDefinition("59815", "FMA", "3.2", "Lips"), new[] { "Lips", "Lip" });
                add(new CodeDefinition("52748", "FMA", "3.2", "Mandible"), new[] { "Mandible" });
                add(new CodeDefinition("20292", "FMA", "3.2", "Oral cavity"), new[] { "Oral cavity", "OralCavity", "Cavity_Oral" });
                add(new CodeDefinition("59798", "FMA", "3.2", "Parotid left"), new[] { "Parotid_L", "ParotidL", "Parotid left", "Left parotid", "Parotid Gland Left", "Left parotid gland" });
                add(new CodeDefinition("59797", "FMA", "3.2", "Parotid right"), new[] { "Parotid_R", "ParotidR", "Parotid right", "Right parotid", "Parotid Gland Right", "Right parotid gland" });
                add(new CodeDefinition("320436", "FMA", "3.2", "Both parotids"), new[] { "Both parotids", "Both_parotids", "Both parotid", "Both_parotid", "Parotids" });
                add(new CodeDefinition("7647", "FMA", "3.2", "Spinal cord"), new[] { "Spinal cord", "SpinalCord", "Cord" });
                add(new CodeDefinition("9680", "FMA", "3.2", "Spinal canal"), new[] { "Spinal canal", "SpinalCanal", "SpineCanal", "Spine_Canal", "Spine canal" });
                add(new CodeDefinition("59803", "FMA", "3.2", "Submandibular gland left"), new[] { "Submandibular gland left", "Submandibular_L", "SubmandibularL", "Submand_L", "Glnd_Submand_L", "Left submandibular gland" });
                add(new CodeDefinition("59802", "FMA", "3.2", "Submandibular gland right"), new[] { "Submandibular gland right", "Submandibular_R", "SubmandibularR", "Submand_R", "Glnd_Submand_R", "Right submandibular gland" });
                add(new CodeDefinition("9603", "FMA", "3.2", "Thyroid gland"), new[] { "Thyroid gland", "Thyroid", "Glnd_Thyroid" });
                add(new CodeDefinition("55476", "FMA", "3.2", "Supraglottic part of larynx"), new[] { "Supraglottic Larynx", "SupraglotticLarynx", "Supraglottic part of larynx", "Larynx_SG" });
                add(new CodeDefinition("55414", "FMA", "3.2", "Glottis"), new[] { "Glottis", "Larynx_Glottis" });
                add(new CodeDefinition("46620", "FMA", "3.2", "Constrictor muscle of pharynx"), new[] { "Pharyngeal Constrictors", "PharyngealConstrictors", "Constrictor muscle of pharynx", "Musc_Constrict" });
                add(new CodeDefinition("46621", "FMA", "3.2", "Superior pharyngeal constrictor"), new[] { "Pharyngeal Constrictor Superior", "Superior pharyngeal constrictor", "Musc_Constrict_S" });
                add(new CodeDefinition("46622", "FMA", "3.2", "Middle pharyngeal constrictor"), new[] { "Pharyngeal Constrictor Middle", "Middle pharyngeal constrictor", "Musc_Constrict_M" });
                add(new CodeDefinition("46623", "FMA", "3.2", "Inferior pharyngeal constrictor"), new[] { "Pharyngeal Constrictor Inferior", "Inferior pharyngeal constrictor", "Musc_Constrict_I" });

                // --- Thorax ---
                add(new CodeDefinition("3734", "FMA", "3.2", "Aorta"), new[] { "Aorta" });
                add(new CodeDefinition("5906", "FMA", "3.2", "Brachial plexus"), new[] { "Brachial plexus", "BrachialPlexus", "BrachialPlex" });
                add(new CodeDefinition("321497", "FMA", "3.2", "Breast left"), new[] { "Breast_L", "BreastL", "Breast left", "Left breast" });
                add(new CodeDefinition("321496", "FMA", "3.2", "Breast right"), new[] { "Breast_R", "BreastR", "Breast right", "Right breast" });
                add(new CodeDefinition("268893", "FMA", "3.2", "Both breasts"), new[] { "Both breasts", "Both_breasts", "Both breast", "Both_breast", "Breasts" });
                add(new CodeDefinition("26660", "FMA", "3.2", "Bronchial tree"), new[] { "Bronchial tree", "BronchialTree", "PBT" });
                add(new CodeDefinition("7405", "FMA", "3.2", "Main bronchus"), new[] { "Main bronchus", "MainBronchus", "Bronchus" });
                add(new CodeDefinition("7131", "FMA", "3.2", "Esophagus"), new[] { "Esophagus" });
                add(new CodeDefinition("7088", "FMA", "3.2", "Heart"), new[] { "Heart" });
                add(new CodeDefinition("3862", "FMA", "3.2", "Anterior interventricular branch of LCA"), new[] { "LAD", "Anterior interventricular branch of LCA", "A_LAD", "Left anterior descending" });
                add(new CodeDefinition("7310", "FMA", "3.2", "Lung left"), new[] { "Lung_L", "LungL", "Lung left", "Left lung" });
                add(new CodeDefinition("7309", "FMA", "3.2", "Lung right"), new[] { "Lung_R", "LungR", "Lung right", "Right lung" });
                add(new CodeDefinition("68877", "FMA", "3.2", "Both lungs"), new[] { "Both lungs", "Both_lungs", "Both lung", "Both_lung", "Lungs" });
                add(new CodeDefinition("66326", "FMA", "3.2", "Pulmonary artery"), new[] { "Pulmonary artery", "PulmonaryArtery", "A_Pulmonary" });
                add(new CodeDefinition("4720", "FMA", "3.2", "Superior vena cava"), new[] { "Superior vena cava", "SuperiorVenaCava", "SVC", "V_VenaCava_S" });
                add(new CodeDefinition("10951", "FMA", "3.2", "Inferior vena cava"), new[] { "Inferior vena cava", "InferiorVenaCava", "IVC", "V_VenaCava_I" });
                add(new CodeDefinition("7394", "FMA", "3.2", "Trachea"), new[] { "Trachea" });
                add(new CodeDefinition("50060", "FMA", "3.2", "Chest wall"), new[] { "Chest wall", "ChestWall" });
                add(new CodeDefinition("25559", "FMA", "3.2", "Left lateral chest wall"), new[] { "Left Chest Wall", "LeftChestWall", "ChestWall_L", "Chest_Wall_L", "Left lateral chest wall" });
                add(new CodeDefinition("25558", "FMA", "3.2", "Right lateral chest wall"), new[] { "Right Chest Wall", "RightChestWall", "ChestWall_R", "Chest_Wall_R", "Right lateral chest wall" });
                add(new CodeDefinition("71331", "FMA", "3.2", "Set of ribs"), new[] { "Ribs", "Set of ribs", "Set of rips" });
                add(new CodeDefinition("264793", "FMA", "3.2", "Set of left ribs"), new[] { "Ribs left", "Ribs_L", "RibsL", "Set of left ribs" });
                add(new CodeDefinition("264792", "FMA", "3.2", "Set of right ribs"), new[] { "Ribs right", "Ribs_R", "RibsR", "Set of right ribs" });
                add(new CodeDefinition("T-D3219", "SRT", "", "Great vessels of the heart"), new[] { "Great vessels", "GreatVessels", "GreatVes", "Great vessels of the heart" });

                // --- Abdomen & Bowel ---
                add(new CodeDefinition("7206", "FMA", "3.2", "Duodenum"), new[] { "Duodenum" });
                add(new CodeDefinition("7197", "FMA", "3.2", "Liver"), new[] { "Liver" });
                add(new CodeDefinition("7198", "FMA", "3.2", "Pancreas"), new[] { "Pancreas" });
                add(new CodeDefinition("7148", "FMA", "3.2", "Stomach"), new[] { "Stomach" });
                add(new CodeDefinition("7205", "FMA", "3.2", "Left kidney"), new[] { "Kidney_L", "KidneyL", "Kidney left", "Left kidney" });
                add(new CodeDefinition("7204", "FMA", "3.2", "Right kidney"), new[] { "Kidney_R", "KidneyR", "Kidney right", "Right kidney" });
                add(new CodeDefinition("264815", "FMA", "3.2", "Both kidneys"), new[] { "Both kidneys", "Both_kidneys", "Both Kidney", "Both_Kidney", "Kidneys" });
                add(new CodeDefinition("7196", "FMA", "3.2", "Spleen"), new[] { "Spleen" });
                add(new CodeDefinition("7202", "FMA", "3.2", "Gall bladder"), new[] { "Gall bladder", "GallBladder", "Gallbladder" });
                add(new CodeDefinition("66645", "FMA", "3.2", "Portal vein"), new[] { "Portal vein", "PortalVein" });
                add(new CodeDefinition("7199", "FMA", "3.2", "Bowel"), new[] { "Bowel", "Intestine" });
                add(new CodeDefinition("7201", "FMA", "3.2", "Large bowel"), new[] { "Large bowel", "LargeBowel", "Bowel_Large", "Large intestine" });
                add(new CodeDefinition("7200", "FMA", "3.2", "Small bowel"), new[] { "Small bowel", "SmallBowel", "Bowel_Small", "Small Bowel + Duodenum", "SmallBowel+Duodenum" });
                add(new CodeDefinition("7200-7206", "99VMS_STRUCTCODE", "1.0", "Small bowel non-duodenum"), new[] { "Small bowel non-duodenum", "SmallBowelNonDuodenum", "Small Bowel without Duodenum", "SmallBowelWithoutDuodenum", "SmallBowel_wo_Duod" });
                add(new CodeDefinition("14548", "FMA", "3.2", "Sigmoid colon"), new[] { "Sigmoid", "Sigmoid colon", "SigmoidColon" });
                add(new CodeDefinition("14543", "FMA", "3.2", "Colon"), new[] { "Colon" });
                add(new CodeDefinition("14545", "FMA", "3.2", "Large bowel - ascending colon"), new[] { "Ascending colon", "AscendingColon", "Large bowel - ascending colon" });
                add(new CodeDefinition("14546", "FMA", "3.2", "Transverse colon"), new[] { "Transverse colon", "TransverseColon" });
                add(new CodeDefinition("14547", "FMA", "3.2", "Large bowel - descending colon"), new[] { "Descending colon", "DescendingColon", "Large bowel - descending colon" });

                // --- Pelvis (Femur head & neck 32843/32842 ONLY — NO Femur whole 24475/24474) ---
                add(new CodeDefinition("52590", "FMA", "3.2", "Cauda equina"), new[] { "Cauda equina", "CaudaEquina", "Cauda" });
                add(new CodeDefinition("5909", "FMA", "3.2", "Sacral plexus"), new[] { "Sacral plexus", "SacralPlexus" });
                add(new CodeDefinition("19386", "FMA", "3.2", "Seminal vesicle"), new[] { "Seminal vesicle", "SeminalVesicle" });
                add(new CodeDefinition("19386_Proximal", "99VMS_STRUCTCODE", "1.0", "Proximal seminal vesicle"), new[] { "Proximal seminal vesicle", "ProximalSeminalVesicle" });
                add(new CodeDefinition("19614", "FMA", "3.2", "Penile bulb"), new[] { "Penile bulb", "PenileBulb" });
                add(new CodeDefinition("9600", "FMA", "3.2", "Prostate"), new[] { "Prostate" });
                add(new CodeDefinition("14544", "FMA", "3.2", "Rectum"), new[] { "Rectum" });
                add(new CodeDefinition("15900", "FMA", "3.2", "Urinary bladder"), new[] { "Bladder", "Urinary bladder", "UrinaryBladder" });
                add(new CodeDefinition("15703", "FMA", "3.2", "Anal canal"), new[] { "Anal canal", "AnalCanal" });
                add(new CodeDefinition("19667", "FMA", "3.2", "Urethra"), new[] { "Urethra" });
                add(new CodeDefinition("17558", "FMA", "3.2", "Uterus"), new[] { "Uterus" });
                add(new CodeDefinition("32843", "FMA", "3.2", "Femur head & neck left"), new[] { "Femur head & neck left", "Femur Head and Neck Left", "Femur_L", "FemurL", "FemoralHead_L", "FemurHeadNeck_L" });
                add(new CodeDefinition("32842", "FMA", "3.2", "Femur head & neck right"), new[] { "Femur head & neck right", "Femur Head and Neck Right", "Femur_R", "FemurR", "FemoralHead_R", "FemurHeadNeck_R" });
                add(new CodeDefinition("Femurs", "99VMS_STRUCTCODE", "1.0", "Set of femurs"), new[] { "Both femurs", "Both_femurs", "Both femur", "Both_femur", "Set of femurs", "Femurs" });

                return map;
            }
        }

        #endregion

        #region 9. Paired Organs, Aliases & Utility Helpers

        private static bool IsChbtAliasKey(string normalizedKey)
        {
            if (string.IsNullOrEmpty(normalizedKey))
                return false;

            return normalizedKey.Equals("chbt", StringComparison.OrdinalIgnoreCase) ||
                   normalizedKey.Equals("centralhepatobiliarytract", StringComparison.OrdinalIgnoreCase) ||
                   normalizedKey.Equals("centralhepatobiliarytract(chbt)", StringComparison.OrdinalIgnoreCase);
        }

        private static bool IsFormulaDerivableName(string name)
        {
            if (string.IsNullOrWhiteSpace(name))
                return false;

            // Keep verified Ethos OAR names containing '-' or '+' out of generic formula-derivable patterns
            string compact = NormalizeKey(name);
            if (compact.Equals("smallbowelnon-duodenum", StringComparison.OrdinalIgnoreCase) ||
                compact.Equals("smallbowel+duodenum", StringComparison.OrdinalIgnoreCase))
                return false;

            if (IsChbtAliasKey(compact))
                return true;

            return name.IndexOf("PRV", StringComparison.OrdinalIgnoreCase) >= 0 ||
                   name.IndexOf("Ring", StringComparison.OrdinalIgnoreCase) >= 0 ||
                   name.IndexOf("-", StringComparison.OrdinalIgnoreCase) >= 0 ||
                   name.IndexOf("+", StringComparison.OrdinalIgnoreCase) >= 0 ||
                   name.IndexOf("Eff", StringComparison.OrdinalIgnoreCase) >= 0 ||
                   name.IndexOf("Uninvolved", StringComparison.OrdinalIgnoreCase) >= 0 ||
                   name.StartsWith("opt", StringComparison.OrdinalIgnoreCase) ||
                   name.Equals("tmp", StringComparison.OrdinalIgnoreCase);
        }

        private static bool IsTargetStructureName(string name)
        {
            if (string.IsNullOrWhiteSpace(name))
                return false;

            string trimmed = name.Trim();
            return trimmed.StartsWith("PTV", StringComparison.OrdinalIgnoreCase) ||
                   trimmed.StartsWith("CTV", StringComparison.OrdinalIgnoreCase) ||
                   trimmed.StartsWith("GTV", StringComparison.OrdinalIgnoreCase) ||
                   trimmed.StartsWith("ITV", StringComparison.OrdinalIgnoreCase) ||
                   trimmed.StartsWith("IGTV", StringComparison.OrdinalIgnoreCase);
        }

        private static EthosCategory InferCategoryForName(string name, bool isFromOarList)
        {
            if (IsTargetStructureName(name))
            {
                return EthosCategory.Target;
            }

            CodeDefinition specialCr;
            if (StructureRegistry.TryResolveSpecialControlRegion(name, out specialCr))
            {
                return EthosCategory.ControlRegion;
            }

            if (IsFormulaDerivableName(name))
            {
                return EthosCategory.ControlRegion;
            }

            return isFromOarList ? EthosCategory.OAR : EthosCategory.ControlRegion;
        }

        private class PairedOrganSpec
        {
            public string KeyPrefix;        // e.g. "kidney", "lung", "parotid", "breast", "femur", "hippocampus", "cochlea"
            public string LeftName;         // e.g. "Kidney_L"
            public string RightName;        // e.g. "Kidney_R"
            public string CompositeName;    // e.g. "Both_kidneys", "Hippocampi", "Cochleas"
            public string CompositeSchema;
            public string CompositeCode;
            public string LeftCode;
            public string RightCode;
            public string[] Keywords;       // substrings matching organ root (used with 'each' or 'combine')
            public string[] PluralExact;    // normalized keys that mean the combined composite organ directly
        }

        // Exact 7 paired organs supporting the 3-organ composite rule & 2-organ *_each rule:
        // Kidney, Lung, Parotid, Breast, Femur, Hippocampus, Cochlea
        private static readonly PairedOrganSpec[] PairedOrgans = new[]
        {
            new PairedOrganSpec
            {
                KeyPrefix = "kidney",
                LeftName = "Kidney_L", RightName = "Kidney_R", CompositeName = "Both_kidneys",
                CompositeSchema = "FMA", CompositeCode = "264815", LeftCode = "7205", RightCode = "7204",
                Keywords = new[] { "kidney" },
                PluralExact = new[] { "kidneys", "bothkidneys", "bothkidney" }
            },
            new PairedOrganSpec
            {
                KeyPrefix = "lung",
                LeftName = "Lung_L", RightName = "Lung_R", CompositeName = "Both_lungs",
                CompositeSchema = "FMA", CompositeCode = "68877", LeftCode = "7310", RightCode = "7309",
                Keywords = new[] { "lung" },
                PluralExact = new[] { "lungs", "bothlungs", "bothlung" }
            },
            new PairedOrganSpec
            {
                KeyPrefix = "parotid",
                LeftName = "Parotid_L", RightName = "Parotid_R", CompositeName = "Both_parotids",
                CompositeSchema = "FMA", CompositeCode = "320436", LeftCode = "59798", RightCode = "59797",
                Keywords = new[] { "parotid" },
                PluralExact = new[] { "parotids", "bothparotids", "bothparotid" }
            },
            new PairedOrganSpec
            {
                KeyPrefix = "breast",
                LeftName = "Breast_L", RightName = "Breast_R", CompositeName = "Both_breasts",
                CompositeSchema = "FMA", CompositeCode = "268893", LeftCode = "321497", RightCode = "321496",
                Keywords = new[] { "breast" },
                PluralExact = new[] { "breasts", "bothbreasts", "bothbreast" }
            },
            new PairedOrganSpec
            {
                KeyPrefix = "femur",
                LeftName = "Femur_L", RightName = "Femur_R", CompositeName = "Both_femurs",
                CompositeSchema = "99VMS_STRUCTCODE", CompositeCode = "Femurs", LeftCode = "32843", RightCode = "32842",
                Keywords = new[] { "femur", "femoral" },
                PluralExact = new[] { "femurs", "bothfemurs", "bothfemur", "setoffemurs" }
            },
            new PairedOrganSpec
            {
                KeyPrefix = "hippocampus",
                LeftName = "Hippocampus_L", RightName = "Hippocampus_R", CompositeName = "Hippocampi",
                CompositeSchema = "99VMS_STRUCTCODE", CompositeCode = "275020_Both", LeftCode = "275024", RightCode = "275022",
                Keywords = new[] { "hippocamp" },
                PluralExact = new[] { "hippocampi", "hippocampuses", "bothhippocampi", "bothhippocampus" }
            },
            new PairedOrganSpec
            {
                KeyPrefix = "cochlea",
                LeftName = "Cochlea_L", RightName = "Cochlea_R", CompositeName = "Cochleas",
                CompositeSchema = "99VMS_STRUCTCODE", CompositeCode = "60201_Both", LeftCode = "60203", RightCode = "60202",
                Keywords = new[] { "cochlea" },
                PluralExact = new[] { "cochleas", "bothcochleas", "bothcochlea" }
            }
        };

        private static PairedOrganSpec FindPairedOrganByCompositeCode(string schema, string code)
        {
            if (string.IsNullOrEmpty(schema) || string.IsNullOrEmpty(code))
                return null;

            return PairedOrgans.FirstOrDefault(p =>
                p.CompositeSchema.Equals(schema, StringComparison.OrdinalIgnoreCase) &&
                p.CompositeCode.Equals(code, StringComparison.OrdinalIgnoreCase));
        }

        private static PairedOrganSpec FindPairedOrganByCompositeKey(string canonicalKey)
        {
            if (string.IsNullOrEmpty(canonicalKey))
                return null;

            return PairedOrgans.FirstOrDefault(p =>
                p.PluralExact.Contains(canonicalKey, StringComparer.OrdinalIgnoreCase));
        }

        // Matches *_each priority keyword for the 7 paired organs (e.g., Kidney_each, Lung_each, Parotid_each,
        // Breast_each, Femur_each, Hippocampus_each, Cochlea_each, or spaced/plural variants like "Kidneys each").
        private static PairedOrganSpec MatchPairedEachKeyword(string rawToken)
        {
            if (string.IsNullOrWhiteSpace(rawToken))
                return null;

            string trimmed = rawToken.Trim();
            if (trimmed.IndexOf("each", StringComparison.OrdinalIgnoreCase) < 0)
                return null;

            // Avoid matching formula-derived names like "Kidney_each_PRV"
            if (IsFormulaDerivableName(trimmed))
                return null;

            foreach (PairedOrganSpec spec in PairedOrgans)
            {
                if (spec.Keywords.Any(kw => trimmed.IndexOf(kw, StringComparison.OrdinalIgnoreCase) >= 0))
                {
                    return spec;
                }
            }

            return null;
        }

        // Supports the 7 paired organs:
        //   - Combined (e.g., Kidneys, Kidneys*combine*, Both kidneys, Lungs, Parotids, Breasts, Femurs, Hippocampi, Cochleas):
        //       Returns [CompositeName] for constraints and outputs componentPair so Left & Right are also created (3 organs total).
        //   - Each (e.g., Kidney_each, Kidneys*each*, Lung_each, Parotid_each, Breast_each, Femur_each, Hippocampus_each, Cochlea_each):
        //       Returns [LeftName, RightName] (2 organs total; no composite organ created).
        private static List<string> ExpandAndNormalizeOarNames(string rawOarId, out PairedOrganSpec compositePair)
        {
            compositePair = null;
            List<string> results = new List<string>();
            if (string.IsNullOrWhiteSpace(rawOarId))
                return results;

            string trimmed = rawOarId.Trim();

            // Never apply paired-organ expansion to formula-derived structures like Lungs-GTVs, Lung_PRV, Kidney-PTV
            if (!IsFormulaDerivableName(trimmed))
            {
                bool hasEach = trimmed.IndexOf("each", StringComparison.OrdinalIgnoreCase) >= 0;
                bool hasCombine = trimmed.IndexOf("combin", StringComparison.OrdinalIgnoreCase) >= 0;
                string compact = NormalizeKey(trimmed);

                foreach (PairedOrganSpec spec in PairedOrgans)
                {
                    bool matchesKeyword = spec.Keywords.Any(kw => trimmed.IndexOf(kw, StringComparison.OrdinalIgnoreCase) >= 0);
                    if (!matchesKeyword)
                        continue;

                    if (hasEach)
                    {
                        results.Add(spec.LeftName);
                        results.Add(spec.RightName);
                        return results;
                    }

                    if (hasCombine || spec.PluralExact.Contains(compact, StringComparer.OrdinalIgnoreCase))
                    {
                        compositePair = spec;
                        results.Add(spec.CompositeName);
                        return results;
                    }
                }
            }

            if (IsChbtAliasKey(NormalizeKey(trimmed)))
            {
                results.Add("CHBT");
                return results;
            }

            // Preserve sanitized Rx typo names (e.g., SpineCanal / Spine_Canal / Cord / LiverEff / Lungs-GTVs)
            results.Add(NormalizeStructureName(trimmed));
            return results;
        }

        // Maps Rx typo aliases to a shared lookup key without renaming the XML <Name>
        private static string CanonicalAliasKey(string name)
        {
            string key = NormalizeKey(name);
            if (key.Equals("spinecanal", StringComparison.OrdinalIgnoreCase))
                return "spinalcanal";
            if (Regex.IsMatch(key, @"^cord(?=[+\-]|prv$|$)", RegexOptions.IgnoreCase))
                return "spinalcord" + key.Substring(4);
            if (key.Equals("livereff", StringComparison.OrdinalIgnoreCase))
                return "liver-gtvs";
            if (key.Equals("lungseff", StringComparison.OrdinalIgnoreCase) ||
                key.Equals("lungeff", StringComparison.OrdinalIgnoreCase) ||
                key.Equals("lung-gtvs", StringComparison.OrdinalIgnoreCase) ||
                key.Equals("lungs-gtvs", StringComparison.OrdinalIgnoreCase))
                return "lungs-gtvs";
            if (IsChbtAliasKey(key))
                return "chbt";

            // Map composite organ aliases (plural / *combin* / Both_*) to their canonical composite key
            if (!IsFormulaDerivableName(name) && key.IndexOf("each", StringComparison.OrdinalIgnoreCase) < 0)
            {
                bool hasCombine = key.IndexOf("combin", StringComparison.OrdinalIgnoreCase) >= 0;
                foreach (PairedOrganSpec spec in PairedOrgans)
                {
                    if (spec.PluralExact.Contains(key, StringComparer.OrdinalIgnoreCase) ||
                        (hasCombine && spec.Keywords.Any(kw => key.IndexOf(kw, StringComparison.OrdinalIgnoreCase) >= 0)))
                    {
                        return NormalizeKey(spec.CompositeName);
                    }
                }
            }

            return key;
        }

        private static string NormalizeStructureName(string rawName)
        {
            if (string.IsNullOrWhiteSpace(rawName))
                return string.Empty;
            return Regex.Replace(rawName.Trim(), @"\s+", "_");
        }

        private static string NormalizeKey(string name)
        {
            if (string.IsNullOrWhiteSpace(name))
                return string.Empty;
            return Regex.Replace(name, @"[\s_]+", string.Empty).ToLowerInvariant();
        }

        private static string NormalizeFullWidthChars(string text)
        {
            return text
                .Replace('（', '(')
                .Replace('）', ')')
                .Replace('，', ',')
                .Replace('＝', '=')
                .Replace('＋', '+')
                .Replace('－', '-');
        }

        private static string SafeValueToString(object rawVal)
        {
            if (rawVal == null)
                return string.Empty;

            if (rawVal is double)
            {
                double d = (double)rawVal;
                return double.IsNaN(d) ? string.Empty : d.ToString(CultureInfo.InvariantCulture);
            }

            return Convert.ToString(rawVal, CultureInfo.InvariantCulture).Trim();
        }

        private static double DoseValueToGy(DoseValue dv)
        {
            if (dv.IsUndefined() || double.IsNaN(dv.Dose))
                return double.NaN;

            string unit = (dv.UnitAsString ?? string.Empty).Replace(" ", string.Empty);
            if (unit.Equals("cGy", StringComparison.OrdinalIgnoreCase))
                return dv.Dose / 100.0;

            return dv.Dose;
        }

        private static double ConvertDoseToGyOrPercent(double rawValue, string unitStr)
        {
            string u = (unitStr ?? string.Empty).Replace(" ", string.Empty);
            if (u.Equals("%", StringComparison.OrdinalIgnoreCase) || string.IsNullOrEmpty(u))
                return Truncate2Decimals(rawValue);

            double doseGy = u.Equals("cGy", StringComparison.OrdinalIgnoreCase)
                ? (rawValue / 100.0)
                : rawValue;

            return Truncate2Decimals(doseGy);
        }

        // Converts leading-dot decimals such as ".01" or "D.01cc" -> "0.01" / "D0.01cc"
        private static string NormalizeLeadingDotDecimals(string text)
        {
            if (string.IsNullOrEmpty(text))
                return string.Empty;
            return Regex.Replace(text, @"(?<!\d)\.(\d+)", "0.$1");
        }

        private static bool TryParseCleanDouble(string raw, out double value)
        {
            value = double.NaN;
            if (string.IsNullOrWhiteSpace(raw))
                return false;

            string cleaned = NormalizeLeadingDotDecimals(Regex.Replace(raw, @"[^0-9\.\-]", string.Empty));
            return double.TryParse(cleaned, NumberStyles.Any, CultureInfo.InvariantCulture, out value) && !double.IsNaN(value);
        }

        private static double Truncate2Decimals(double v)
        {
            return Math.Truncate(v * 100.0 + 1e-9) / 100.0;
        }

        private static bool IsRelativeUnit(string unit)
        {
            return (unit ?? string.Empty).Replace(" ", string.Empty).Equals("%", StringComparison.OrdinalIgnoreCase);
        }

        private static bool IsVolumeCcUnit(string unit)
        {
            return (unit ?? string.Empty).Replace(" ", string.Empty).Equals("cc", StringComparison.OrdinalIgnoreCase);
        }

        private static bool IsDoseUnit(string unit)
        {
            string u = (unit ?? string.Empty).Replace(" ", string.Empty);
            return u.Equals("Gy", StringComparison.OrdinalIgnoreCase) || u.Equals("cGy", StringComparison.OrdinalIgnoreCase);
        }

        private static string Format2Decimals(double value)
        {
            return Truncate2Decimals(value).ToString("0.##", CultureInfo.InvariantCulture);
        }

        private static string FormatIntMm(double mm)
        {
            return ((int)Math.Round(mm)).ToString(CultureInfo.InvariantCulture);
        }

        private static string SanitizeFileName(string name)
        {
            foreach (char invalid in Path.GetInvalidFileNameChars())
            {
                name = name.Replace(invalid, '_');
            }
            return name;
        }

        #endregion
    }
}
