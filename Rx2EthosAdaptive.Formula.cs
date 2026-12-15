// ==============================================================================
// Rx2EthosAdaptive.Formula.cs — Copyright (c) 2026 Xueyan Lu (MIT License)
// DISCLAIMER: Provided "AS IS" without warranty of any kind. Not a medical device.
// Users assume sole responsibility for testing, validation, and independent
// verification prior to clinical use. The author assumes no responsibility or
// liability for any clinical error. See Rx2EthosAdaptive.cs and LICENSE for details.
// ==============================================================================
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Xml;
using System.Xml.Linq;
using VMS.TPS.Common.Model.API;

namespace VMS.TPS
{
    public partial class Script
    {
        #region 7. Formula Recursive-Descent Parser -> Ethos <StructureArithmetic>

        private class FormulaParser
        {
            private readonly string _input;
            private readonly StructureRegistry _registry;
            private readonly Dictionary<string, EthosStructureEntry> _aliases;
            private readonly HashSet<string> _skippedKeys;
            private readonly List<string> _messages;
            private int _pos;

            public bool HasPositiveMargin { get; private set; }

            public FormulaParser(
                string expression,
                StructureRegistry registry,
                Dictionary<string, EthosStructureEntry> aliases,
                HashSet<string> skippedKeys,
                List<string> messages)
            {
                _input = NormalizeFullWidthChars(expression ?? string.Empty).Trim();
                _registry = registry;
                _aliases = aliases;
                _skippedKeys = skippedKeys;
                _messages = messages;
                _pos = 0;
                HasPositiveMargin = false;
            }

            public XElement Parse()
            {
                XElement node = ParseUnionSub();
                SkipWhitespace();
                if (_pos < _input.Length)
                {
                    throw new FormatException($"Unexpected token near '{_input.Substring(_pos)}'");
                }
                return node;
            }

            private XElement ParseUnionSub()
            {
                XElement left = ParseIntersection();

                while (true)
                {
                    SkipWhitespace();
                    if (_pos >= _input.Length)
                        break;

                    char ch = _input[_pos];
                    if (ch == '+' || ch == '-')
                    {
                        _pos++;
                        SkipWhitespace();

                        double marginMm;
                        if (TryReadDistanceMm(out marginMm))
                        {
                            double signedMm = (ch == '-') ? -marginMm : marginMm;
                            left = BuildStrictSymmetricMargin(left, signedMm);
                            continue;
                        }

                        if (ch == '-')
                        {
                            List<EthosStructureEntry> groupEntries;
                            if (TryReadGroupMacro(out groupEntries))
                            {
                                foreach (EthosStructureEntry member in groupEntries)
                                {
                                    left = CreateBinaryOp("Subtraction", left, CreateStructureOperandXml(member));
                                }
                                continue;
                            }
                        }

                        XElement right = ParseIntersection();
                        if (ch == '+')
                        {
                            left = AppendFlattenedUnion(left, right);
                        }
                        else
                        {
                            left = AppendFlattenedSubtraction(left, right);
                        }
                    }
                    else
                    {
                        break;
                    }
                }

                return left;
            }

            private XElement AppendFlattenedUnion(XElement left, XElement right)
            {
                if (right.Name.LocalName.Equals("Union", StringComparison.OrdinalIgnoreCase))
                {
                    List<XElement> ops = right.Element("Operands").Elements().ToList();
                    if (ops.Count == 2)
                    {
                        XElement step = AppendFlattenedUnion(left, ops[0]);
                        return AppendFlattenedUnion(step, ops[1]);
                    }
                }
                return CreateBinaryOp("Union", left, right);
            }

            private XElement AppendFlattenedSubtraction(XElement left, XElement right)
            {
                if (right.Name.LocalName.Equals("Union", StringComparison.OrdinalIgnoreCase))
                {
                    List<XElement> ops = right.Element("Operands").Elements().ToList();
                    if (ops.Count == 2)
                    {
                        XElement step = AppendFlattenedSubtraction(left, ops[0]);
                        return AppendFlattenedSubtraction(step, ops[1]);
                    }
                }
                return CreateBinaryOp("Subtraction", left, right);
            }

            private XElement ParseIntersection()
            {
                XElement left = ParsePrimary();

                while (true)
                {
                    SkipWhitespace();
                    if (_pos < _input.Length && _input[_pos] == '&')
                    {
                        _pos++;
                        if (_pos < _input.Length && _input[_pos] == '&')
                            _pos++;

                        XElement right = ParsePrimary();

                        if (IsBodyOrBodyMarginNode(right) && IsAlreadyIntersectedWithBody(left))
                        {
                            continue;
                        }
                        if (IsBodyOrBodyMarginNode(left) && IsAlreadyIntersectedWithBody(right))
                        {
                            left = right;
                            continue;
                        }

                        left = CreateBinaryOp("Intersection", left, right);
                    }
                    else
                    {
                        break;
                    }
                }

                return left;
            }

            private XElement ParsePrimary()
            {
                SkipWhitespace();
                if (_pos >= _input.Length)
                    throw new FormatException("Unexpected end of formula.");

                if (_input[_pos] == '(')
                {
                    _pos++;
                    XElement inner = ParseUnionSub();
                    SkipWhitespace();
                    if (_pos >= _input.Length || _input[_pos] != ')')
                        throw new FormatException("Missing closing parenthesis ')'.");
                    _pos++;
                    return inner;
                }

                if (TryConsumeKeyword("AsymMargin") || TryConsumeKeyword("AnisotropicMargin"))
                {
                    return ParseAnisotropicMarginCall();
                }
                if (TryConsumeKeyword("AxisSymMargin") || TryConsumeKeyword("AxisSymmetric"))
                {
                    return ParseAxisSymmetricMarginCall();
                }
                if (TryConsumeKeyword("Wall") || TryConsumeKeyword("Ring"))
                {
                    return ParseWallCall();
                }
                if (TryConsumeKeyword("Margin"))
                {
                    return ParseMarginCall();
                }

                List<EthosStructureEntry> groupEntries;
                if (TryReadGroupMacro(out groupEntries))
                {
                    return BuildUnionOfStructures(groupEntries);
                }

                string structName = ReadStructureToken();
                if (string.IsNullOrWhiteSpace(structName))
                    throw new FormatException($"Expected structure name near '{_input.Substring(_pos)}'");

                if (structName.Equals("BODY", StringComparison.OrdinalIgnoreCase) ||
                    structName.Equals("External", StringComparison.OrdinalIgnoreCase))
                {
                    return CreateBodyOperandXml();
                }

                string normalized = NormalizeStructureName(structName);
                string normKey = CanonicalAliasKey(normalized);

                if (_skippedKeys.Contains(normKey))
                {
                    throw new InvalidOperationException($"Depends on skipped structure '{normalized}'");
                }

                EthosStructureEntry aliasTarget;
                if (_aliases.TryGetValue(normalized, out aliasTarget))
                {
                    return CreateStructureOperandXml(aliasTarget);
                }

                EthosStructureEntry entry = _registry.FindByName(normalized);
                if (entry == null)
                {
                    // Pass isFromOarList: true so verified OARs referenced in formulas (e.g., Liver in 'Liver - GTVs')
                    // register properly under <OARs> with their FMA/SRT code instead of Generic healthy tissue.
                    EthosCategory inferred = InferCategoryForName(normalized, isFromOarList: true);
                    entry = _registry.GetOrRegister(normalized, inferred, isFormulaDerived: false, messages: _messages);
                }

                return CreateStructureOperandXml(entry);
            }

            private XElement ParseMarginCall()
            {
                ExpectChar('(');
                XElement inner = ParseUnionSub();
                ExpectChar(',');
                SkipWhitespace();
                double mm = ReadSignedDistanceMm("Margin");
                ExpectChar(')');
                return BuildStrictSymmetricMargin(inner, mm);
            }

            private XElement BuildStrictSymmetricMargin(XElement operand, double mm)
            {
                EnsureSingleStructureOnly(operand, "Margin");
                ValidateIntegerMmMargin(mm, "Margin");

                if (mm > 0 && !IsBodyNode(operand))
                {
                    HasPositiveMargin = true;
                }

                return new XElement("Margin",
                    new XElement("Operands", operand),
                    new XElement("MarginValue", FormatIntMm(mm)));
            }

            private XElement ParseAnisotropicMarginCall()
            {
                ExpectChar('(');
                XElement inner = ParseUnionSub();
                EnsureSingleStructureOnly(inner, "AnisotropicMargin");
                ExpectChar(',');
                SkipWhitespace();

                if (TryConsumeKeyword("Inner"))
                {
                    throw new NotSupportedException("AnisotropicMargin only supports positive outer margins");
                }
                if (TryConsumeKeyword("Outer"))
                {
                    ExpectChar(',');
                }

                double leftMm = 0, rightMm = 0, antMm = 0, postMm = 0, supMm = 0, infMm = 0;
                int assignedCount = 0;

                while (true)
                {
                    SkipWhitespace();
                    if (_pos >= _input.Length)
                        throw new FormatException("Missing ')' in AsymMargin.");

                    if (_input[_pos] == ')')
                    {
                        _pos++;
                        break;
                    }

                    Match kv = Regex.Match(_input.Substring(_pos), @"^(L|R|A|P|S|I)\s*=\s*([+-]?(?:\d+(?:\.\d+)?|\.\d+))\s*(cm|mm)?", RegexOptions.IgnoreCase);
                    if (!kv.Success)
                        throw new FormatException($"Invalid AsymMargin parameter near '{_input.Substring(_pos)}'");

                    string axis = kv.Groups[1].Value.ToUpperInvariant();
                    string rawNum = kv.Groups[2].Value;
                    string unit = kv.Groups[3].Value;
                    double mm = ParseAndValidateMarginDistanceMm(rawNum, unit, "AnisotropicMargin");

                    ValidatePositiveOnlyMargin(mm, "AnisotropicMargin");

                    switch (axis)
                    {
                        case "L": leftMm = mm; break;
                        case "R": rightMm = mm; break;
                        case "A": antMm = mm; break;
                        case "P": postMm = mm; break;
                        case "S": supMm = mm; break;
                        case "I": infMm = mm; break;
                    }

                    assignedCount++;
                    _pos += kv.Length;
                    SkipWhitespace();
                    if (_pos < _input.Length && _input[_pos] == ',')
                    {
                        _pos++;
                    }
                }

                if (assignedCount < 6)
                {
                    throw new FormatException("AnisotropicMargin requires all 6 positive parameters: L, R, A, P, S, I");
                }

                HasPositiveMargin = true;
                // DICOM HFS: -X=R, +X=L, -Y=A, +Y=P, -Z=I, +Z=S
                return CreateAnisotropicMarginXml(inner, rightMm, antMm, infMm, leftMm, postMm, supMm);
            }

            private XElement ParseAxisSymmetricMarginCall()
            {
                ExpectChar('(');
                XElement inner = ParseUnionSub();
                EnsureSingleStructureOnly(inner, "AxisSymmetric");
                ExpectChar(',');
                SkipWhitespace();

                if (TryConsumeKeyword("Inner"))
                {
                    throw new NotSupportedException("AxisSymmetric margin only supports positive outer margins");
                }
                if (TryConsumeKeyword("Outer"))
                {
                    ExpectChar(',');
                }

                double latMm = 0, apMm = 0, siMm = 0;
                bool hasLat = false, hasAp = false, hasSi = false;

                SkipWhitespace();
                if (Regex.IsMatch(_input.Substring(_pos), @"^(Lat|LR|AP|SI|CC)\s*=", RegexOptions.IgnoreCase))
                {
                    while (true)
                    {
                        SkipWhitespace();
                        if (_pos >= _input.Length)
                            throw new FormatException("Missing ')' in AxisSymMargin.");

                        if (_input[_pos] == ')')
                        {
                            _pos++;
                            break;
                        }

                        Match kv = Regex.Match(_input.Substring(_pos), @"^(Lat|LR|AP|SI|CC)\s*=\s*([+-]?(?:\d+(?:\.\d+)?|\.\d+))\s*(cm|mm)?", RegexOptions.IgnoreCase);
                        if (!kv.Success)
                            throw new FormatException($"Invalid AxisSymMargin parameter near '{_input.Substring(_pos)}'");

                        string axis = kv.Groups[1].Value.ToUpperInvariant();
                        string rawNum = kv.Groups[2].Value;
                        string unit = kv.Groups[3].Value;
                        double mm = ParseAndValidateMarginDistanceMm(rawNum, unit, "AxisSymmetric");

                        ValidatePositiveOnlyMargin(mm, "AxisSymmetric");

                        if (axis == "LAT" || axis == "LR") { latMm = mm; hasLat = true; }
                        else if (axis == "AP") { apMm = mm; hasAp = true; }
                        else if (axis == "SI" || axis == "CC") { siMm = mm; hasSi = true; }

                        _pos += kv.Length;
                        SkipWhitespace();
                        if (_pos < _input.Length && _input[_pos] == ',')
                            _pos++;
                    }
                }
                else
                {
                    latMm = ReadSignedDistanceMm("AxisSymmetric");
                    ValidatePositiveOnlyMargin(latMm, "AxisSymmetric");
                    hasLat = true;

                    ExpectChar(',');
                    apMm = ReadSignedDistanceMm("AxisSymmetric");
                    ValidatePositiveOnlyMargin(apMm, "AxisSymmetric");
                    hasAp = true;

                    ExpectChar(',');
                    siMm = ReadSignedDistanceMm("AxisSymmetric");
                    ValidatePositiveOnlyMargin(siMm, "AxisSymmetric");
                    hasSi = true;

                    ExpectChar(')');
                }

                if (!hasLat || !hasAp || !hasSi)
                {
                    throw new FormatException("AxisSymMargin requires positive Lat, AP, and SI values");
                }

                HasPositiveMargin = true;
                return CreateAnisotropicMarginXml(inner, latMm, apMm, siMm, latMm, apMm, siMm);
            }

            private XElement ParseWallCall()
            {
                ExpectChar('(');
                XElement inner = ParseUnionSub();
                EnsureSingleStructureOnly(inner, "Wall/Ring");
                ExpectChar(',');
                SkipWhitespace();

                double innerMm, outerMm;

                Match mInner = Regex.Match(_input.Substring(_pos), @"^inner\s*=\s*", RegexOptions.IgnoreCase);
                if (mInner.Success) _pos += mInner.Length;
                innerMm = ReadSignedDistanceMm("Wall");
                ValidateIntegerMmMargin(innerMm, "Wall");

                ExpectChar(',');
                SkipWhitespace();

                Match mOuter = Regex.Match(_input.Substring(_pos), @"^outer\s*=\s*", RegexOptions.IgnoreCase);
                if (mOuter.Success) _pos += mOuter.Length;
                outerMm = ReadSignedDistanceMm("Wall");
                ValidateIntegerMmMargin(outerMm, "Wall");

                ExpectChar(')');

                if (innerMm >= outerMm)
                {
                    throw new FormatException($"Wall/Ring requires InnerWallValue ({FormatIntMm(innerMm)}mm) < OuterWallValue ({FormatIntMm(outerMm)}mm)");
                }

                if (outerMm > 0)
                {
                    HasPositiveMargin = true;
                }

                return new XElement("Wall",
                    new XElement("Operands", inner),
                    new XElement("InnerWallValue", FormatIntMm(innerMm)),
                    new XElement("OuterWallValue", FormatIntMm(outerMm)));
            }

            private void EnsureSingleStructureOnly(XElement operand, string opLabel)
            {
                if (!operand.Name.LocalName.Equals("Structure", StringComparison.OrdinalIgnoreCase))
                {
                    throw new NotSupportedException($"{opLabel} on a compound Boolean expression is not supported; please adjust manually in Ethos");
                }
            }

            private void ValidatePositiveOnlyMargin(double mm, string opLabel)
            {
                if (mm <= 0)
                {
                    throw new NotSupportedException($"{opLabel} only supports strictly positive values (> 0 mm)");
                }
                ValidateIntegerMmMargin(mm, opLabel);
            }

            private void ValidateIntegerMmMargin(double mm, string opLabel)
            {
                if (Math.Abs(mm - Math.Round(mm)) > 1e-6)
                {
                    throw new FormatException($"{opLabel} value ({mm.ToString(CultureInfo.InvariantCulture)} mm) must be an integer in mm (cm allows at most 1 decimal place)");
                }
            }

            private double ParseAndValidateMarginDistanceMm(string rawNum, string unit, string opLabel)
            {
                string err;
                double mm;
                if (!TryParseAndValidateMarginTokenMm(rawNum, unit, opLabel, out mm, out err))
                {
                    throw new FormatException(err);
                }
                return mm;
            }

            private bool TryReadGroupMacro(out List<EthosStructureEntry> entries)
            {
                entries = null;
                int saved = _pos;
                SkipWhitespace();

                Match m = Regex.Match(_input.Substring(_pos), @"^(GTVs|PTVs|Targets|CTVs|ITVs)(?=$|[\s\+\-&,\)])", RegexOptions.IgnoreCase);
                if (!m.Success)
                    return false;

                string macro = m.Groups[1].Value.ToUpperInvariant();
                List<EthosStructureEntry> found = (macro == "GTVS")
                    ? _registry.GetGtvGroupMembers(_messages)
                    : _registry.GetGroupMembers(macro);

                if (found.Count == 0)
                {
                    _pos = saved;
                    throw new InvalidOperationException($"Macro '{m.Groups[1].Value}' matched no valid structures");
                }

                _pos += m.Length;
                entries = found;
                return true;
            }

            private XElement BuildUnionOfStructures(List<EthosStructureEntry> entries)
            {
                XElement acc = CreateStructureOperandXml(entries[0]);
                for (int i = 1; i < entries.Count; i++)
                {
                    acc = CreateBinaryOp("Union", acc, CreateStructureOperandXml(entries[i]));
                }
                return acc;
            }

            private bool TryReadDistanceMm(out double mm)
            {
                mm = 0;
                SkipWhitespace();
                Match m = Regex.Match(_input.Substring(_pos), @"^((?:\d+(?:\.\d+)?|\.\d+))\s*(cm|mm)(?=$|[\s\+\-&,\)])", RegexOptions.IgnoreCase);
                if (!m.Success)
                    return false;

                mm = ParseAndValidateMarginDistanceMm(m.Groups[1].Value, m.Groups[2].Value, "Margin");
                _pos += m.Length;
                return true;
            }

            private double ReadSignedDistanceMm(string opLabel)
            {
                SkipWhitespace();
                Match m = Regex.Match(_input.Substring(_pos), @"^([+-]?(?:\d+(?:\.\d+)?|\.\d+))\s*(cm|mm)?", RegexOptions.IgnoreCase);
                if (!m.Success)
                    throw new FormatException($"Expected margin distance near '{_input.Substring(_pos)}'");

                double mm = ParseAndValidateMarginDistanceMm(m.Groups[1].Value, m.Groups[2].Value, opLabel);
                _pos += m.Length;
                return mm;
            }

            private string ReadStructureToken()
            {
                SkipWhitespace();
                if (_pos >= _input.Length)
                    return string.Empty;

                if (_input[_pos] == '"')
                {
                    _pos++;
                    int start = _pos;
                    while (_pos < _input.Length && _input[_pos] != '"')
                        _pos++;
                    string quoted = _input.Substring(start, _pos - start);
                    if (_pos < _input.Length && _input[_pos] == '"')
                        _pos++;
                    return quoted.Trim();
                }

                int tokenStart = _pos;
                while (_pos < _input.Length)
                {
                    char c = _input[_pos];
                    if (c == '+' || c == '&' || c == '(' || c == ')' || c == ',')
                        break;

                    if (c == '-')
                    {
                        bool prevSpace = _pos > tokenStart && char.IsWhiteSpace(_input[_pos - 1]);
                        bool nextSpace = (_pos + 1 < _input.Length) && char.IsWhiteSpace(_input[_pos + 1]);
                        if (prevSpace && nextSpace)
                            break;
                    }

                    _pos++;
                }

                return _input.Substring(tokenStart, _pos - tokenStart).Trim();
            }

            private bool TryConsumeKeyword(string keyword)
            {
                SkipWhitespace();
                if (_pos + keyword.Length > _input.Length)
                    return false;

                string sub = _input.Substring(_pos, keyword.Length);
                if (!sub.Equals(keyword, StringComparison.OrdinalIgnoreCase))
                    return false;

                int after = _pos + keyword.Length;
                if (after < _input.Length && (char.IsLetterOrDigit(_input[after]) || _input[after] == '_'))
                    return false;

                _pos = after;
                return true;
            }

            private void ExpectChar(char expected)
            {
                SkipWhitespace();
                if (_pos >= _input.Length || _input[_pos] != expected)
                    throw new FormatException($"Expected '{expected}' near '{(_pos < _input.Length ? _input.Substring(_pos) : "end")}'");
                _pos++;
            }

            private void SkipWhitespace()
            {
                while (_pos < _input.Length && char.IsWhiteSpace(_input[_pos]))
                    _pos++;
            }

            private XElement CreateBinaryOp(string opName, XElement left, XElement right)
            {
                return new XElement(opName, new XElement("Operands", left, right));
            }
        }

        private static XElement CreateAnisotropicMarginXml(
            XElement singleStructOperand,
            double negX, double negY, double negZ,
            double posX, double posY, double posZ)
        {
            return new XElement("AnisotropicMargin",
                new XElement("Operands", singleStructOperand),
                new XElement("NegativeXMargin", FormatIntMm(negX)),
                new XElement("NegativeYMargin", FormatIntMm(negY)),
                new XElement("NegativeZMargin", FormatIntMm(negZ)),
                new XElement("PositiveXMargin", FormatIntMm(posX)),
                new XElement("PositiveYMargin", FormatIntMm(posY)),
                new XElement("PositiveZMargin", FormatIntMm(posZ)));
        }

        private static XElement CreateStructureOperandXml(EthosStructureEntry s)
        {
            XElement schemaVerEl = string.IsNullOrEmpty(s.SchemaVersion)
                ? new XElement("SchemaVersion")
                : new XElement("SchemaVersion", s.SchemaVersion);

            return new XElement("Structure",
                new XElement("Identifier", s.XmlId),
                new XElement("ClassificationCode",
                    new XElement("Code", s.Code),
                    new XElement("Schema", s.Schema),
                    schemaVerEl,
                    new XElement("Meaning", s.Meaning)));
        }

        private static XElement CreateBodyOperandXml()
        {
            return new XElement("Structure",
                new XElement("Identifier", "Body"),
                new XElement("ClassificationCode",
                    new XElement("Code", "BODY"),
                    new XElement("Schema", "99VMS_STRUCTCODE"),
                    new XElement("SchemaVersion", "1.0"),
                    new XElement("Meaning", "Body plus other external items")));
        }

        #endregion

        #region 7B. Iterative Expansion, Auto-Formulas & Ethos 4-Case Validation

        private static readonly Regex IterativeLhsRegex =
            new Regex(@"^(PTV|CTV|GTV|ITV|IGTV)\[i\]$", RegexOptions.IgnoreCase);

        private static readonly Regex IterativeRhsTokenRegex =
            new Regex(@"(?<![A-Za-z0-9_])(PTV|CTV|GTV|ITV|IGTV)\[i\](?![A-Za-z0-9_])", RegexOptions.IgnoreCase);

        private static bool IsIterativeFormula(FormulaDefinition fd)
        {
            if (fd == null)
                return false;

            return IterativeLhsRegex.IsMatch(fd.TargetName ?? string.Empty) ||
                   IterativeRhsTokenRegex.IsMatch(fd.ExpressionText ?? string.Empty);
        }

        private List<FormulaDefinition> ExpandIterativeFormulas(
            List<FormulaDefinition> rawFormulas,
            List<string> rxTargetNames,
            StructureSet activeStructureSet,
            StructureRegistry registry,
            HashSet<string> skippedInvalidTargetKeys,
            List<string> messages)
        {
            List<FormulaDefinition> expanded = new List<FormulaDefinition>();

            HashSet<string> availableTargetNames = new HashSet<string>(
                rxTargetNames.Concat(registry.GetByCategory(EthosCategory.Target).Select(s => s.Name))
                    .Where(n => !skippedInvalidTargetKeys.Contains(CanonicalAliasKey(n))),
                StringComparer.OrdinalIgnoreCase);

            if (activeStructureSet != null && activeStructureSet.Structures != null)
            {
                foreach (Structure s in activeStructureSet.Structures)
                {
                    if (s == null || string.IsNullOrWhiteSpace(s.Id))
                        continue;
                    string cleanId = NormalizeStructureName(s.Id);
                    if (IsTargetStructureName(cleanId) && !skippedInvalidTargetKeys.Contains(CanonicalAliasKey(cleanId)))
                    {
                        availableTargetNames.Add(cleanId);
                    }
                }
            }

            foreach (FormulaDefinition fd in rawFormulas)
            {
                Match lhsIterMatch = IterativeLhsRegex.Match(fd.TargetName ?? string.Empty);
                MatchCollection rhsIterMatches = IterativeRhsTokenRegex.Matches(fd.ExpressionText ?? string.Empty);

                if (!lhsIterMatch.Success && rhsIterMatches.Count == 0)
                {
                    expanded.Add(fd);
                    if (IsTargetStructureName(fd.TargetName) && !skippedInvalidTargetKeys.Contains(CanonicalAliasKey(fd.TargetName)))
                    {
                        availableTargetNames.Add(fd.TargetName);
                    }
                    continue;
                }

                if (!lhsIterMatch.Success)
                {
                    messages.Add($"[Formula: {fd.TargetName}] -> Skipped: iterative target placeholder used on RHS without matching iterative LHS (e.g., PTV[i] = GTV[i] + 3mm): {fd.RawLine}");
                    continue;
                }

                string lhsPrefix = lhsIterMatch.Groups[1].Value;
                List<string> rhsPrefixes = rhsIterMatches
                    .Cast<Match>()
                    .Select(m => m.Groups[1].Value)
                    .Distinct(StringComparer.OrdinalIgnoreCase)
                    .ToList();

                List<string> candidateLhsTargets = rxTargetNames
                    .Where(t => t.StartsWith(lhsPrefix, StringComparison.OrdinalIgnoreCase) &&
                                !skippedInvalidTargetKeys.Contains(CanonicalAliasKey(t)))
                    .ToList();

                List<string> matchedTargets = new List<string>();

                foreach (string lhsTarget in candidateLhsTargets)
                {
                    string suffix = lhsTarget.Substring(lhsPrefix.Length);

                    bool allRhsMatched = true;
                    Dictionary<string, string> prefixToResolvedName = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

                    foreach (string rPrefix in rhsPrefixes)
                    {
                        string expectedName = rPrefix + suffix;
                        string actualMatch = availableTargetNames.FirstOrDefault(n =>
                            n.Equals(expectedName, StringComparison.OrdinalIgnoreCase));

                        if (string.IsNullOrEmpty(actualMatch))
                        {
                            allRhsMatched = false;
                            break;
                        }

                        prefixToResolvedName[rPrefix] = actualMatch;
                    }

                    if (!allRhsMatched)
                        continue;

                    string concreteExpr = IterativeRhsTokenRegex.Replace(fd.ExpressionText, m =>
                    {
                        string p = m.Groups[1].Value;
                        return prefixToResolvedName.ContainsKey(p) ? prefixToResolvedName[p] : m.Value;
                    });

                    expanded.Add(new FormulaDefinition
                    {
                        RawLine = $"{lhsTarget} = {concreteExpr}",
                        TargetName = lhsTarget,
                        ExpressionText = concreteExpr
                    });
                    matchedTargets.Add(lhsTarget);
                    availableTargetNames.Add(lhsTarget);
                }

                if (matchedTargets.Count == 0)
                {
                    messages.Add($"[Formula: {fd.TargetName}] -> No matching target pairs found in Rx/StructureSet for iterative formula: {fd.RawLine}");
                }
            }

            return expanded;
        }

        // If Rx contains LiverEff or Liver-GTVs without an explicit user [Formula],
        // auto-generate: Liver - GTVs - CTVs - ITVs (left-associative Ethos Case Combination),
        // keeping the original Rx <Name> (e.g., LiverEff or Liver-GTVs).
        private void ApplyLiverEffAutoFormulaFallback(StructureRegistry registry, List<string> messages)
        {
            EthosStructureEntry liverEffEntry = registry.FindByName("Liver-GTVs");
            if (liverEffEntry == null || liverEffEntry.ArithmeticRoot != null)
                return;

            List<EthosStructureEntry> subtractTargets = registry.GetByCategory(EthosCategory.Target)
                .Where(t =>
                    t.Name.StartsWith("GTV", StringComparison.OrdinalIgnoreCase) ||
                    t.Name.StartsWith("CTV", StringComparison.OrdinalIgnoreCase) ||
                    t.Name.StartsWith("ITV", StringComparison.OrdinalIgnoreCase) ||
                    t.Name.StartsWith("IGTV", StringComparison.OrdinalIgnoreCase))
                .ToList();

            if (subtractTargets.Count == 0)
            {
                messages.Add($"[{liverEffEntry.Name}] -> No user formula provided and no valid GTV/CTV/ITV targets exist to auto-generate 'Liver - GTVs - CTVs - ITVs'.");
                return;
            }

            EthosStructureEntry liverEntry = registry.GetOrRegister("Liver", EthosCategory.OAR, isFormulaDerived: false, messages: messages);

            XElement expr = CreateStructureOperandXml(liverEntry);
            foreach (EthosStructureEntry t in subtractTargets)
            {
                expr = new XElement("Subtraction",
                    new XElement("Operands", expr, CreateStructureOperandXml(t)));
            }

            string validationError;
            if (!ValidateEthosArithmeticTree(expr, out validationError))
            {
                messages.Add($"[{liverEffEntry.Name}] -> Auto-formula skipped ({validationError}).");
                return;
            }

            liverEffEntry.ArithmeticRoot = new XElement("StructureArithmetic", expr);
        }

        // If Rx contains Lungs-GTVs / LungsEff without an explicit user [Formula],
        // auto-generate: Union(Lung_L, Lung_R) - GTVs - CTVs - ITVs (matching Ethos XML Case Combination),
        // keeping the original Rx <Name> (e.g., Lungs-GTVs or LungsEff).
        private void ApplyLungsMinusGtvsAutoFormulaFallback(StructureRegistry registry, List<string> messages)
        {
            EthosStructureEntry lungsEffEntry = registry.FindByName("Lungs-GTVs");
            if (lungsEffEntry == null || lungsEffEntry.ArithmeticRoot != null)
                return;

            List<EthosStructureEntry> subtractTargets = registry.GetByCategory(EthosCategory.Target)
                .Where(t =>
                    t.Name.StartsWith("GTV", StringComparison.OrdinalIgnoreCase) ||
                    t.Name.StartsWith("CTV", StringComparison.OrdinalIgnoreCase) ||
                    t.Name.StartsWith("ITV", StringComparison.OrdinalIgnoreCase) ||
                    t.Name.StartsWith("IGTV", StringComparison.OrdinalIgnoreCase))
                .ToList();

            if (subtractTargets.Count == 0)
            {
                messages.Add($"[{lungsEffEntry.Name}] -> No user formula provided and no valid GTV/CTV/ITV targets exist to auto-generate 'Lungs - GTVs - CTVs - ITVs'.");
                return;
            }

            EthosStructureEntry lungL = registry.GetOrRegister("Lung_L", EthosCategory.OAR, isFormulaDerived: false, messages: messages);
            EthosStructureEntry lungR = registry.GetOrRegister("Lung_R", EthosCategory.OAR, isFormulaDerived: false, messages: messages);

            XElement expr = new XElement("Union",
                new XElement("Operands", CreateStructureOperandXml(lungL), CreateStructureOperandXml(lungR)));

            foreach (EthosStructureEntry t in subtractTargets)
            {
                expr = new XElement("Subtraction",
                    new XElement("Operands", expr, CreateStructureOperandXml(t)));
            }

            string validationError;
            if (!ValidateEthosArithmeticTree(expr, out validationError))
            {
                messages.Add($"[{lungsEffEntry.Name}] -> Auto-formula skipped ({validationError}).");
                return;
            }

            lungsEffEntry.ArithmeticRoot = new XElement("StructureArithmetic", expr);
        }

        // If Rx contains CHBT / CentralHepatoBiliaryTract / CentralHepatoBiliaryTract(CHBT) without an explicit user [Formula],
        // auto-register Portal_Vein (FMA 66645, Portal vein) and auto-generate: CHBT = Portal_Vein + 1.5 cm (15 mm uniform Margin).
        private void ApplyChbtAutoFormulaFallback(StructureRegistry registry, List<string> messages)
        {
            EthosStructureEntry chbtEntry = registry.FindByName("CHBT");
            if (chbtEntry == null || chbtEntry.ArithmeticRoot != null)
                return;

            EthosStructureEntry portalVeinEntry = registry.GetOrRegister("Portal_Vein", EthosCategory.OAR, isFormulaDerived: false, messages: messages);

            XElement expr = new XElement("Margin",
                new XElement("Operands", CreateStructureOperandXml(portalVeinEntry)),
                new XElement("MarginValue", FormatIntMm(15.0)));

            string validationError;
            if (!ValidateEthosArithmeticTree(expr, out validationError))
            {
                messages.Add($"[{chbtEntry.Name}] -> Auto-formula skipped ({validationError}).");
                return;
            }

            chbtEntry.ArithmeticRoot = new XElement("StructureArithmetic", expr);
            if (messages != null)
            {
                messages.Add($"[{chbtEntry.Name}] -> Auto-generated formula: CHBT = Portal_Vein + 1.5 cm. Please double-check with MD, as not all MDs use the same CHBT margin formula.");
            }
        }

        // Ethos Case Intersection only accepts two plain <Structure> operands (or cropping a valid operation to BODY).
        // When a user writes a compound intersection like:
        //   PTV3000_Pancrs = (GTV5000_Pancrs + 0.3 cm) && (bowel_PRV + stomach_PRV)
        // this helper decomposes any non-structure operand into a validated helper ControlRegion (reusing identical helpers)
        // so every emitted <ContouringProtocol> strictly satisfies one of Ethos's 4 UI-supported cases.
        private bool TryNormalizeIntersectionForEthos(
            string ownerName,
            ref XElement exprNode,
            StructureRegistry registry,
            Dictionary<string, EthosStructureEntry> helperCache,
            List<string> messages,
            out string error)
        {
            error = string.Empty;
            if (exprNode == null || !exprNode.Name.LocalName.Equals("Intersection", StringComparison.OrdinalIgnoreCase))
                return true;

            List<XElement> ops = exprNode.Element("Operands") != null
                ? exprNode.Element("Operands").Elements().ToList()
                : new List<XElement>();

            if (ops.Count != 2)
            {
                error = "Intersection must have exactly 2 operands";
                return false;
            }

            // Already valid direct Intersection(StructA, StructB) or explicit Body crop
            if (IsPlainStructureNode(ops[0]) && IsPlainStructureNode(ops[1]))
                return true;

            if (IsBodyOrBodyMarginNode(ops[1]))
            {
                XElement innerLeft = ops[0];
                if (!TryNormalizeIntersectionForEthos(ownerName, ref innerLeft, registry, helperCache, messages, out error))
                    return false;

                // If innerLeft is itself an Intersection, materialize it first so Body crop wraps a valid single structure/case
                if (innerLeft.Name.LocalName.Equals("Intersection", StringComparison.OrdinalIgnoreCase))
                {
                    EthosStructureEntry hLeft = MaterializeHelperControlRegion(ownerName, innerLeft, registry, helperCache, messages, out error);
                    if (hLeft == null) return false;
                    exprNode = new XElement("Intersection", new XElement("Operands", CreateStructureOperandXml(hLeft), ops[1]));
                }
                else
                {
                    exprNode = new XElement("Intersection", new XElement("Operands", innerLeft, ops[1]));
                }
                return true;
            }

            if (IsBodyOrBodyMarginNode(ops[0]))
            {
                XElement innerRight = ops[1];
                if (!TryNormalizeIntersectionForEthos(ownerName, ref innerRight, registry, helperCache, messages, out error))
                    return false;

                if (innerRight.Name.LocalName.Equals("Intersection", StringComparison.OrdinalIgnoreCase))
                {
                    EthosStructureEntry hRight = MaterializeHelperControlRegion(ownerName, innerRight, registry, helperCache, messages, out error);
                    if (hRight == null) return false;
                    exprNode = new XElement("Intersection", new XElement("Operands", ops[0], CreateStructureOperandXml(hRight)));
                }
                else
                {
                    exprNode = new XElement("Intersection", new XElement("Operands", ops[0], innerRight));
                }
                return true;
            }

            // Compound Intersection(A, B): decompose any non-plain-structure operand into a helper ControlRegion
            XElement leftOp = ops[0];
            XElement rightOp = ops[1];

            if (!IsPlainStructureNode(leftOp))
            {
                if (!TryNormalizeIntersectionForEthos(ownerName, ref leftOp, registry, helperCache, messages, out error))
                    return false;

                EthosStructureEntry hLeft = MaterializeHelperControlRegion(ownerName, leftOp, registry, helperCache, messages, out error);
                if (hLeft == null)
                    return false;

                leftOp = CreateStructureOperandXml(hLeft);
            }

            if (!IsPlainStructureNode(rightOp))
            {
                if (!TryNormalizeIntersectionForEthos(ownerName, ref rightOp, registry, helperCache, messages, out error))
                    return false;

                EthosStructureEntry hRight = MaterializeHelperControlRegion(ownerName, rightOp, registry, helperCache, messages, out error);
                if (hRight == null)
                    return false;

                rightOp = CreateStructureOperandXml(hRight);
            }

            exprNode = new XElement("Intersection", new XElement("Operands", leftOp, rightOp));
            return true;
        }

        private EthosStructureEntry MaterializeHelperControlRegion(
            string ownerName,
            XElement subExpr,
            StructureRegistry registry,
            Dictionary<string, EthosStructureEntry> helperCache,
            List<string> messages,
            out string error)
        {
            error = string.Empty;
            if (!ValidateEthosArithmeticTree(subExpr, out error))
                return null;

            XElement arithRoot = new XElement("StructureArithmetic", subExpr);
            string cacheKey = SerializeStructureArithmetic(arithRoot);

            EthosStructureEntry cached;
            if (helperCache.TryGetValue(cacheKey, out cached))
                return cached;

            string helperName = "tmp";
            int idx = 1;
            while (registry.FindByName(helperName) != null)
            {
                helperName = "tmp" + idx.ToString(CultureInfo.InvariantCulture);
                idx++;
            }

            EthosStructureEntry helper = registry.GetOrRegister(helperName, EthosCategory.ControlRegion, isFormulaDerived: true, messages: messages);
            helper.ArithmeticRoot = arithRoot;
            helperCache[cacheKey] = helper;
            return helper;
        }

        // Extracts subtracted target names from Liver-GTVs / Lungs-GTVs formula (if defined),
        // falling back to all registered GTV/CTV/ITV targets.
        private static List<string> ResolveOrganSubtractTargetNames(StructureRegistry registry, string derivedOrganName)
        {
            List<string> result = new List<string>();
            EthosStructureEntry derivedEntry = registry.FindByName(derivedOrganName);

            if (derivedEntry != null && derivedEntry.ArithmeticRoot != null)
            {
                foreach (XElement subEl in derivedEntry.ArithmeticRoot.Descendants("Subtraction"))
                {
                    XElement ops = subEl.Element("Operands");
                    if (ops == null) continue;
                    List<XElement> children = ops.Elements().ToList();
                    if (children.Count == 2 && children[1].Name.LocalName == "Structure")
                    {
                        string xmlId = children[1].Element("Identifier") != null ? children[1].Element("Identifier").Value : string.Empty;
                        EthosStructureEntry target = registry.FindByXmlId(xmlId);
                        if (target != null && !result.Any(n => n.Equals(target.Name, StringComparison.OrdinalIgnoreCase)))
                        {
                            result.Add(target.Name);
                        }
                    }
                }
            }

            if (result.Count == 0)
            {
                foreach (EthosStructureEntry t in registry.GetByCategory(EthosCategory.Target))
                {
                    if (t.Name.StartsWith("GTV", StringComparison.OrdinalIgnoreCase) ||
                        t.Name.StartsWith("CTV", StringComparison.OrdinalIgnoreCase) ||
                        t.Name.StartsWith("ITV", StringComparison.OrdinalIgnoreCase) ||
                        t.Name.StartsWith("IGTV", StringComparison.OrdinalIgnoreCase))
                    {
                        if (!result.Any(n => n.Equals(t.Name, StringComparison.OrdinalIgnoreCase)))
                            result.Add(t.Name);
                    }
                }
            }

            return result;
        }

        // Strict Ethos 4-Special-Case Arithmetic Validator:
        //   1. Case Margin:       Margin/AnisotropicMargin(SingleStruct), optionally intersected with Body
        //   2. Case Wall:         Wall(SingleStruct), optionally intersected with Body
        //   3. Case Intersection: Intersection(SingleStructA, SingleStructB)
        //   4. Case Combination:  Left-associative Union/Subtraction of SingleStruct or Margin(SingleStruct),
        //                         optionally intersected at root with Body or Margin(Body, val)
        private static bool ValidateEthosArithmeticTree(XElement rootExpr, out string error)
        {
            error = string.Empty;
            if (rootExpr == null)
            {
                error = "Empty expression";
                return false;
            }

            XElement core = rootExpr;
            bool hasBodyCrop = false;

            if (rootExpr.Name.LocalName.Equals("Intersection", StringComparison.OrdinalIgnoreCase))
            {
                List<XElement> ops = rootExpr.Element("Operands") != null
                    ? rootExpr.Element("Operands").Elements().ToList()
                    : new List<XElement>();

                if (ops.Count != 2)
                {
                    error = "Intersection must have exactly 2 operands";
                    return false;
                }

                if (IsPlainStructureNode(ops[0]) && IsPlainStructureNode(ops[1]))
                {
                    return true;
                }

                if (IsBodyOrBodyMarginNode(ops[1]))
                {
                    core = ops[0];
                    hasBodyCrop = true;
                }
                else if (IsBodyOrBodyMarginNode(ops[0]))
                {
                    core = ops[1];
                    hasBodyCrop = true;
                }
                else
                {
                    error = "Ethos Intersection only supports two single structures (or cropping a valid operation to BODY)";
                    return false;
                }
            }

            string coreName = core.Name.LocalName;

            if (coreName.Equals("Margin", StringComparison.OrdinalIgnoreCase) ||
                coreName.Equals("AnisotropicMargin", StringComparison.OrdinalIgnoreCase))
            {
                List<XElement> ops = core.Element("Operands") != null
                    ? core.Element("Operands").Elements().ToList()
                    : new List<XElement>();

                if (ops.Count == 1 && IsPlainStructureNode(ops[0]))
                    return true;

                error = $"{coreName} operand must be a single structure";
                return false;
            }

            if (coreName.Equals("Wall", StringComparison.OrdinalIgnoreCase))
            {
                List<XElement> ops = core.Element("Operands") != null
                    ? core.Element("Operands").Elements().ToList()
                    : new List<XElement>();

                if (ops.Count == 1 && IsPlainStructureNode(ops[0]))
                    return true;

                error = "Wall operand must be a single structure";
                return false;
            }

            if (coreName.Equals("Union", StringComparison.OrdinalIgnoreCase) ||
                coreName.Equals("Subtraction", StringComparison.OrdinalIgnoreCase))
            {
                if (IsValidCombinationChain(core))
                    return true;

                error = "Combination contains nested operators not supported by Ethos (only Union/Subtraction of single structures or symmetric Margins is allowed)";
                return false;
            }

            error = hasBodyCrop
                ? $"Unsupported operand '{coreName}' inside Body Intersection"
                : $"Unsupported top-level operator '{coreName}'";
            return false;
        }

        private static bool IsValidCombinationChain(XElement node)
        {
            string name = node.Name.LocalName;
            if (!name.Equals("Union", StringComparison.OrdinalIgnoreCase) &&
                !name.Equals("Subtraction", StringComparison.OrdinalIgnoreCase))
            {
                return false;
            }

            List<XElement> ops = node.Element("Operands") != null
                ? node.Element("Operands").Elements().ToList()
                : new List<XElement>();

            if (ops.Count != 2)
                return false;

            XElement left = ops[0];
            XElement right = ops[1];

            if (!IsCombinationLeafNode(right))
                return false;

            return IsCombinationLeafNode(left) || IsValidCombinationChain(left);
        }

        private static bool IsCombinationLeafNode(XElement node)
        {
            if (IsPlainStructureNode(node))
                return true;

            if (node.Name.LocalName.Equals("Margin", StringComparison.OrdinalIgnoreCase))
            {
                List<XElement> ops = node.Element("Operands") != null
                    ? node.Element("Operands").Elements().ToList()
                    : new List<XElement>();
                return ops.Count == 1 && IsPlainStructureNode(ops[0]);
            }

            return false;
        }

        private static bool IsPlainStructureNode(XElement node)
        {
            return node != null && node.Name.LocalName.Equals("Structure", StringComparison.OrdinalIgnoreCase);
        }

        private static bool IsBodyNode(XElement node)
        {
            return IsPlainStructureNode(node) &&
                   node.Element("Identifier") != null &&
                   node.Element("Identifier").Value.Equals("Body", StringComparison.OrdinalIgnoreCase);
        }

        private static bool IsBodyOrBodyMarginNode(XElement node)
        {
            if (IsBodyNode(node))
                return true;

            if (node != null && node.Name.LocalName.Equals("Margin", StringComparison.OrdinalIgnoreCase))
            {
                List<XElement> ops = node.Element("Operands") != null
                    ? node.Element("Operands").Elements().ToList()
                    : new List<XElement>();
                return ops.Count == 1 && IsBodyNode(ops[0]);
            }

            return false;
        }

        private static bool IsAlreadyIntersectedWithBody(XElement node)
        {
            if (node == null || !node.Name.LocalName.Equals("Intersection", StringComparison.OrdinalIgnoreCase))
                return false;

            XElement ops = node.Element("Operands");
            return ops != null && ops.Elements().Any(IsBodyOrBodyMarginNode);
        }

        private void PreRegisterReferencedBaseTargets(
            string expressionText,
            StructureRegistry registry,
            HashSet<string> skippedInvalidTargetKeys,
            List<string> messages)
        {
            string norm = NormalizeFullWidthChars(expressionText ?? string.Empty);
            MatchCollection matches = Regex.Matches(norm, @"\b(GTV|CTV|ITV|IGTV|PTV)[A-Za-z0-9_]*(?!\[i\])\b", RegexOptions.IgnoreCase);
            foreach (Match m in matches)
            {
                string tok = m.Value;
                if (tok.Equals("GTVs", StringComparison.OrdinalIgnoreCase) ||
                    tok.Equals("CTVs", StringComparison.OrdinalIgnoreCase) ||
                    tok.Equals("ITVs", StringComparison.OrdinalIgnoreCase) ||
                    tok.Equals("PTVs", StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                string clean = NormalizeStructureName(tok);
                if (skippedInvalidTargetKeys.Contains(CanonicalAliasKey(clean)))
                    continue;

                registry.GetOrRegister(clean, EthosCategory.Target, isFormulaDerived: false, messages: messages);
            }
        }

        private bool ValidateSubtractionHyphenSpacing(string expression, out string error)
        {
            error = string.Empty;
            string s = NormalizeFullWidthChars(expression ?? string.Empty);
            bool inQuotes = false;

            for (int i = 0; i < s.Length; i++)
            {
                char c = s[i];
                if (c == '"')
                {
                    inQuotes = !inQuotes;
                    continue;
                }
                if (inQuotes || c != '-')
                    continue;

                int prevNonSpace = i - 1;
                while (prevNonSpace >= 0 && char.IsWhiteSpace(s[prevNonSpace]))
                    prevNonSpace--;

                bool afterArgDelimiter = (prevNonSpace < 0) || s[prevNonSpace] == '(' || s[prevNonSpace] == ',' || s[prevNonSpace] == '=';
                bool followedByDigit = (i + 1 < s.Length) && char.IsDigit(s[i + 1]);
                if (afterArgDelimiter && followedByDigit)
                    continue;

                bool spaceBefore = (i > 0) && char.IsWhiteSpace(s[i - 1]);
                bool spaceAfter = (i + 1 < s.Length) && char.IsWhiteSpace(s[i + 1]);

                if (spaceBefore != spaceAfter)
                {
                    error = "Malformed '-' spacing (use spaces on BOTH sides for subtraction, e.g., 'Liver - GTVs')";
                    return false;
                }
            }

            return true;
        }

        private string SerializeStructureArithmetic(XElement arithmeticRoot)
        {
            StringBuilder sb = new StringBuilder();
            XmlWriterSettings settings = new XmlWriterSettings
            {
                OmitXmlDeclaration = true,
                Indent = true,
                IndentChars = "  ",
                NewLineChars = "\r\n",
                NewLineHandling = NewLineHandling.Replace
            };
            using (XmlWriter writer = XmlWriter.Create(sb, settings))
            {
                arithmeticRoot.Save(writer);
            }
            sb.Append("\r\n");
            return sb.ToString();
        }

        // Extracts all structure names and group macros referenced on the RHS of a formula
        // for inline Rx validation (ignores BODY/External, function names, margin distances, and axis parameters).
        private static void ExtractFormulaRhsReferences(
            string expressionText,
            out List<string> structureTokens,
            out List<string> groupMacros)
        {
            structureTokens = new List<string>();
            groupMacros = new List<string>();

            string s = NormalizeFullWidthChars(expressionText ?? string.Empty);
            int pos = 0;
            int len = s.Length;

            while (pos < len)
            {
                while (pos < len && char.IsWhiteSpace(s[pos]))
                    pos++;
                if (pos >= len)
                    break;

                char c = s[pos];
                if (c == '(' || c == ')' || c == '+' || c == '&' || c == ',')
                {
                    pos++;
                    continue;
                }

                // Subtraction operator (spaces on both sides)
                if (c == '-' && pos > 0 && char.IsWhiteSpace(s[pos - 1]) && pos + 1 < len && char.IsWhiteSpace(s[pos + 1]))
                {
                    pos++;
                    continue;
                }

                string rest = s.Substring(pos);

                // Skip function keywords followed by '('
                Match funcMatch = Regex.Match(rest, @"^(AsymMargin|AnisotropicMargin|AxisSymMargin|AxisSymmetric|Margin|Wall|Ring)(?=\s*\()", RegexOptions.IgnoreCase);
                if (funcMatch.Success)
                {
                    pos += funcMatch.Length;
                    continue;
                }

                // Skip named axis / wall parameters (L=2mm, Lat=3cm, inner=-5mm, etc.)
                Match namedParam = Regex.Match(rest, @"^(L|R|A|P|S|I|Lat|LR|AP|SI|CC|inner|outer)\s*=\s*[+-]?(?:\d+(?:\.\d+)?|\.\d+)\s*(cm|mm)?", RegexOptions.IgnoreCase);
                if (namedParam.Success)
                {
                    pos += namedParam.Length;
                    continue;
                }

                // Skip Outer/Inner keywords inside margin function calls
                Match dirKeyword = Regex.Match(rest, @"^(Outer|Inner)(?=\s*[,\)])", RegexOptions.IgnoreCase);
                if (dirKeyword.Success)
                {
                    pos += dirKeyword.Length;
                    continue;
                }

                // Skip standalone signed/unsigned distances (e.g., 3 mm, 0.4 cm, -5mm, .3cm)
                Match distMatch = Regex.Match(rest, @"^[+-]?(?:\d+(?:\.\d+)?|\.\d+)\s*(cm|mm)?(?=$|[\s\+\-&,\)])", RegexOptions.IgnoreCase);
                if (distMatch.Success)
                {
                    pos += distMatch.Length;
                    continue;
                }

                // Group macros (GTVs, PTVs, Targets, CTVs, ITVs)
                Match macroMatch = Regex.Match(rest, @"^(GTVs|PTVs|Targets|CTVs|ITVs)(?=$|[\s\+\-&,\)])", RegexOptions.IgnoreCase);
                if (macroMatch.Success)
                {
                    string macro = macroMatch.Groups[1].Value;
                    if (!groupMacros.Any(m => m.Equals(macro, StringComparison.OrdinalIgnoreCase)))
                        groupMacros.Add(macro);
                    pos += macroMatch.Length;
                    continue;
                }

                // Quoted structure name
                string token;
                if (c == '"')
                {
                    pos++;
                    int start = pos;
                    while (pos < len && s[pos] != '"')
                        pos++;
                    token = s.Substring(start, pos - start).Trim();
                    if (pos < len && s[pos] == '"')
                        pos++;
                }
                else
                {
                    int tokenStart = pos;
                    while (pos < len)
                    {
                        char ch = s[pos];
                        if (ch == '+' || ch == '&' || ch == '(' || ch == ')' || ch == ',')
                            break;
                        if (ch == '-')
                        {
                            bool prevSpace = pos > tokenStart && char.IsWhiteSpace(s[pos - 1]);
                            bool nextSpace = (pos + 1 < len) && char.IsWhiteSpace(s[pos + 1]);
                            if (prevSpace && nextSpace)
                                break;
                        }
                        pos++;
                    }
                    token = s.Substring(tokenStart, pos - tokenStart).Trim();
                }

                if (string.IsNullOrWhiteSpace(token))
                    continue;

                if (token.Equals("BODY", StringComparison.OrdinalIgnoreCase) ||
                    token.Equals("External", StringComparison.OrdinalIgnoreCase))
                    continue;

                if (!structureTokens.Any(t => t.Equals(token, StringComparison.OrdinalIgnoreCase)))
                    structureTokens.Add(token);
            }
        }

        // Strict Ethos margin precision rule:
        //   - cm: up to 1 decimal place (e.g., 0.3 cm -> 3 mm, 1.5 cm -> 15 mm; rejects 0.35 cm)
        //   - mm (or omitted unit, which defaults to mm): integer ONLY (no decimal point allowed, e.g., 3 mm; rejects 3.5 mm or 3.0 mm)
        private static bool TryParseAndValidateMarginTokenMm(
            string rawNum,
            string unit,
            string opLabel,
            out double mm,
            out string error)
        {
            mm = 0;
            error = string.Empty;

            string trimmedNum = (rawNum ?? string.Empty).Trim();
            string trimmedUnit = (unit ?? string.Empty).Trim();
            bool isCm = trimmedUnit.Equals("cm", StringComparison.OrdinalIgnoreCase);

            int dotIdx = trimmedNum.IndexOf('.');
            if (isCm)
            {
                if (dotIdx >= 0)
                {
                    int decimalDigits = trimmedNum.Length - dotIdx - 1;
                    if (decimalDigits > 1)
                    {
                        error = $"{opLabel} value '{trimmedNum} cm' exceeds maximum 1 decimal place for cm (Ethos margins must be integer mm, e.g., 0.3 cm or 3 mm)";
                        return false;
                    }
                }
            }
            else
            {
                if (dotIdx >= 0)
                {
                    string unitLabel = string.IsNullOrEmpty(trimmedUnit) ? "mm" : trimmedUnit;
                    error = $"{opLabel} value '{trimmedNum} {unitLabel}' must be an integer in mm (decimals are only allowed for cm, up to 1 decimal place)";
                    return false;
                }
            }

            double val;
            if (!double.TryParse(NormalizeLeadingDotDecimals(trimmedNum), NumberStyles.Any, CultureInfo.InvariantCulture, out val) || double.IsNaN(val))
            {
                error = $"Invalid {opLabel} distance '{trimmedNum}{trimmedUnit}'";
                return false;
            }

            mm = isCm ? val * 10.0 : val;
            if (Math.Abs(mm - Math.Round(mm)) > 1e-6)
            {
                error = $"{opLabel} value '{trimmedNum} {(isCm ? "cm" : "mm")}' must resolve to an integer mm value";
                return false;
            }

            mm = Math.Round(mm);
            return true;
        }

        // Inline WPF pre-validator for all margin tokens inside a formula expression
        private static bool ValidateFormulaMarginTokens(string expressionText, out string error)
        {
            error = string.Empty;
            string s = NormalizeFullWidthChars(expressionText ?? string.Empty);
            int pos = 0;
            int len = s.Length;

            while (pos < len)
            {
                while (pos < len && char.IsWhiteSpace(s[pos]))
                    pos++;
                if (pos >= len)
                    break;

                char c = s[pos];
                if (c == '"')
                {
                    pos++;
                    while (pos < len && s[pos] != '"') pos++;
                    if (pos < len) pos++;
                    continue;
                }

                if (c == '(' || c == ')' || c == '+' || c == '&' || c == ',')
                {
                    pos++;
                    continue;
                }

                if (c == '-' && pos > 0 && char.IsWhiteSpace(s[pos - 1]) && pos + 1 < len && char.IsWhiteSpace(s[pos + 1]))
                {
                    pos++;
                    continue;
                }

                string rest = s.Substring(pos);

                // Skip function keywords
                Match funcMatch = Regex.Match(rest, @"^(AsymMargin|AnisotropicMargin|AxisSymMargin|AxisSymmetric|Margin|Wall|Ring)(?=\s*\()", RegexOptions.IgnoreCase);
                if (funcMatch.Success)
                {
                    pos += funcMatch.Length;
                    continue;
                }

                // Check named axis/wall parameters (L=2.5mm, Lat=0.35cm, inner=-5.5mm, etc.)
                Match namedParam = Regex.Match(rest, @"^(L|R|A|P|S|I|Lat|LR|AP|SI|CC|inner|outer)\s*=\s*([+-]?(?:\d+(?:\.\d+)?|\.\d+))\s*(cm|mm)?(?=$|[\s\+\-&,\)])", RegexOptions.IgnoreCase);
                if (namedParam.Success)
                {
                    double mm;
                    if (!TryParseAndValidateMarginTokenMm(namedParam.Groups[2].Value, namedParam.Groups[3].Value, "Margin", out mm, out error))
                        return false;
                    pos += namedParam.Length;
                    continue;
                }

                // Skip Outer/Inner keywords
                Match dirKeyword = Regex.Match(rest, @"^(Outer|Inner)(?=\s*[,\)])", RegexOptions.IgnoreCase);
                if (dirKeyword.Success)
                {
                    pos += dirKeyword.Length;
                    continue;
                }

                // Check standalone distance tokens (e.g., 3.5 mm, 0.35 cm, -5.5mm, positional numbers in Ring/AxisSymMargin)
                Match distMatch = Regex.Match(rest, @"^([+-]?(?:\d+(?:\.\d+)?|\.\d+))\s*(cm|mm)?(?=$|[\s\+\-&,\)])", RegexOptions.IgnoreCase);
                if (distMatch.Success)
                {
                    double mm;
                    if (!TryParseAndValidateMarginTokenMm(distMatch.Groups[1].Value, distMatch.Groups[2].Value, "Margin", out mm, out error))
                        return false;
                    pos += distMatch.Length;
                    continue;
                }

                // Advance past structure token (which may contain dots/numbers like PTV50.4)
                int tokenStart = pos;
                while (pos < len)
                {
                    char ch = s[pos];
                    if (ch == '+' || ch == '&' || ch == '(' || ch == ')' || ch == ',')
                        break;
                    if (ch == '-')
                    {
                        bool prevSpace = pos > tokenStart && char.IsWhiteSpace(s[pos - 1]);
                        bool nextSpace = (pos + 1 < len) && char.IsWhiteSpace(s[pos + 1]);
                        if (prevSpace && nextSpace)
                            break;
                    }
                    pos++;
                }
            }

            return true;
        }

        #endregion
    }
}
