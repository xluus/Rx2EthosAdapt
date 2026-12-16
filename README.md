# Rx2EthosAdapt
Read-only ESAPI plug-in for Varian Eclipse/ARIA (v18.0/18.1) that exports Draft prescriptions into import-ready Ethos Adaptive Template XML files (&lt;TreatmentInstruction> v2.0), with live snippet autocomplete, inline Dry-Run validation, MVS conversion, paired-organ handling, and Ethos 4-Case structure arithmetic.

## Documentation
- **Clinical Users:** [Dosimetrist User Guide](dosimetrist_user_guide.md)
- **Structure Codes Reference:** [Verified Ethos Structure Catalog](ethos_structure_catalog.md)
- **Developers & Build/Tests:** [Developer README](rx2ethosadaptive_developer_readme.md)

## Disclaimer
**This Eclipse Scripting API (ESAPI) script is NOT a medical device and is NOT cleared or approved by the FDA or any other regulatory authority for clinical use.** It is provided **"AS IS"**, without warranty of any kind, express or implied, and is not affiliated with or endorsed by Varian Medical Systems.

Any user or institution running this script assumes **sole and full responsibility** for commissioning, testing, validating, and independently verifying all outputs (including exported XML templates, structure names/codes, derivation formulas, doses, fractions, constraints, and priorities) prior to any clinical use, and takes **sole and full responsibility for all clinical results**. In no event shall the author or copyright holder be liable for any clinical error, treatment planning error, patient harm, or damages arising from the use or misuse of this software. See [LICENSE](LICENSE) for full MIT license terms.
