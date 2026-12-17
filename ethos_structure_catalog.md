# Rx2EthosAdaptive — Verified Ethos Structure Catalog (v1.0.0.2)

Complete reference of all verified Ethos XML structure codes exported by **Rx2EthosAdaptive** (`<TreatmentInstruction>`, SchemaVersion `2.0`), extracted directly from [Rx2EthosAdaptive.Catalog.cs](Rx2EthosAdaptive.Catalog.cs).

### Key Catalog Rules
- **Single-instance OAR uniqueness:** Every OAR code below (and `Bowel bag`) may appear **at most once** per Ethos XML. Only the 4 multi-instance Control Region codes (`HealthyTissue`, `A-11100`, `NormalTissue`, `RID49905`) and Target codes may appear multiple times.
- **Automatic `Rt` / `Lt` laterality aliases:** Every Left/Right OAR automatically accepts `Rt` and `Lt` variants (e.g., `Rt Kidney`, `Kidney_Rt`, `Lt_Lung`, `Lung_Lt`).
- **Built-in Ethos composite OARs (7):** `Both kidneys`, `Both lungs`, `Both parotids`, `Both breasts`, `Set of femurs`, `Hippocampi`, and `Cochleas` are derived internally by Ethos from their Left/Right components and never emit `<ContouringProtocol>`.
- **Empty `SchemaVersion`:** Entries with blank `SchemaVersion` export as `<SchemaVersion />` in XML.

---

## Targets (4 Codes — Multi-Instance Allowed)

| Meaning | Code | Schema | SchemaVersion | Matching Prefixes |
|---|---|---|---|---|
| Gross tumor volume | `R-429E0` | `SRT` | | `GTV*` |
| Clinical target volume | `R-429EB` | `SRT` | | `CTV*` |
| Internal target volume | `ITV` | `99VMS_STRUCTCODE` | `1.0` | `ITV*`, `IGTV*` |
| Planning target volume | `R-429EC` | `SRT` | | `PTV*` (default target code) |

---

## Control Regions & Built-In Body (5 Control Regions + Body)

| Meaning | Code | Schema | SchemaVersion | Multi-Instance | Routing / Notes |
|---|---|---|---|---|---|
| Generic healthy tissue | `HealthyTissue` | `99VMS_STRUCTCODE` | `1.0` | Yes | All PRVs, formula-derived Control Regions, and unlisted OARs |
| Pacemaker | `A-11100` | `SRT` | | Yes | Name containing `Pacemaker` |
| Markers | `RID49905` | `RADLEX` | | Yes | Name containing `Marker` or `Fiducial` |
| Unidentified structure | `NormalTissue` | `99VMS_STRUCTCODE` | `1.0` | Yes | `Unidentified structure` |
| Bowel bag | `R-FE3B6` | `SRT` | | **No (max 1)** | `Bowel bag`, `BowelBag` |
| Body plus other external items | `BODY` | `99VMS_STRUCTCODE` | `1.0` | Built-in | Built-in Ethos `Body` operand (used in `& BODY` / `ContourRing`) |

---

## Verified OARs (93 Codes — Single-Instance Only)

### Body & Bone (2)

| Meaning | Code | Schema | SchemaVersion | Accepted Aliases |
|---|---|---|---|---|
| Bones | `5018` | `FMA` | `3.2` | `Bones`, `Bone`, `Bone organ` |
| Bony pelvis | `16580` | `FMA` | `3.2` | `Pelvic Bones`, `PelvicBones`, `Bony pelvis`, `BonyPelvis` |

### Head & Neck (34)

| Meaning | Code | Schema | SchemaVersion | Accepted Aliases |
|---|---|---|---|---|
| Brain | `50801` | `FMA` | `3.2` | `Brain` |
| Brainstem | `79876` | `FMA` | `3.2` | `Brainstem`, `BrainStem`, `Brain stem` |
| Left eyeball | `12515` | `FMA` | `3.2` | `Eye_L`, `EyeL`, `Eye left`, `Left eye`, `Eye Globe Left`, `Left eyeball`, `Eyeball_L` |
| Right eyeball | `12514` | `FMA` | `3.2` | `Eye_R`, `EyeR`, `Eye right`, `Right eye`, `Eye Globe Right`, `Right eyeball`, `Eyeball_R` |
| Left lacrimal gland | `59103` | `FMA` | `3.2` | `Lacrimal_L`, `LacrimalL`, `Lacrimal left`, `Left lacrimal`, `Lacrimal Gland Left`, `Left lacrimal gland`, `Glnd_Lacrimal_L` |
| Right lacrimal gland | `59102` | `FMA` | `3.2` | `Lacrimal_R`, `LacrimalR`, `Lacrimal right`, `Right lacrimal`, `Lacrimal Gland Right`, `Right lacrimal gland`, `Glnd_Lacrimal_R` |
| Left lens | `58243` | `FMA` | `3.2` | `Lens_L`, `LensL`, `Lens left`, `Left lens` |
| Right lens | `58242` | `FMA` | `3.2` | `Lens_R`, `LensR`, `Lens right`, `Right lens` |
| Optic chiasm | `62045` | `FMA` | `3.2` | `Optic Chiasm`, `OpticChiasm`, `Chiasm` |
| Left optic nerve | `50878` | `FMA` | `3.2` | `OpticNerve_L`, `OpticNerveL`, `Optic Nerve Left`, `Left optic nerve`, `OpticNrv_L` |
| Right optic nerve | `50875` | `FMA` | `3.2` | `OpticNerve_R`, `OpticNerveR`, `Optic Nerve Right`, `Right optic nerve`, `OpticNrv_R` |
| Left cochlea | `60203` | `FMA` | `3.2` | `Cochlea_L`, `CochleaL`, `Cochlea left`, `Left cochlea` |
| Right cochlea | `60202` | `FMA` | `3.2` | `Cochlea_R`, `CochleaR`, `Cochlea right`, `Right cochlea` |
| Cochleas | `60201_Both` | `99VMS_STRUCTCODE` | `1.0` | `Cochleas`, `Both cochleas`, `Both_cochleas`, `Both cochlea`, `Both_cochlea` *(built-in composite)* |
| Hippocampus left | `275024` | `FMA` | `3.2` | `Hippocampus_L`, `HippocampusL`, `Hippocampus left`, `Left hippocampus` |
| Hippocampus right | `275022` | `FMA` | `3.2` | `Hippocampus_R`, `HippocampusR`, `Hippocampus right`, `Right hippocampus` |
| Hippocampi | `275020_Both` | `99VMS_STRUCTCODE` | `1.0` | `Hippocampi`, `Hippocampuses`, `Both hippocampi`, `Both_hippocampi`, `Both hippocampus`, `Both_hippocampus` *(built-in composite)* |
| Lips | `59815` | `FMA` | `3.2` | `Lips`, `Lip` |
| Mandible | `52748` | `FMA` | `3.2` | `Mandible` |
| Oral cavity | `20292` | `FMA` | `3.2` | `Oral cavity`, `OralCavity`, `Cavity_Oral` |
| Parotid left | `59798` | `FMA` | `3.2` | `Parotid_L`, `ParotidL`, `Parotid left`, `Left parotid`, `Parotid Gland Left`, `Left parotid gland` |
| Parotid right | `59797` | `FMA` | `3.2` | `Parotid_R`, `ParotidR`, `Parotid right`, `Right parotid`, `Parotid Gland Right`, `Right parotid gland` |
| Both parotids | `320436` | `FMA` | `3.2` | `Both parotids`, `Both_parotids`, `Both parotid`, `Both_parotid`, `Parotids` *(built-in composite)* |
| Spinal cord | `7647` | `FMA` | `3.2` | `Spinal cord`, `SpinalCord`, `Cord` |
| Spinal canal | `9680` | `FMA` | `3.2` | `Spinal canal`, `SpinalCanal`, `SpineCanal`, `Spine_Canal`, `Spine canal` |
| Submandibular gland left | `59803` | `FMA` | `3.2` | `Submandibular gland left`, `Submandibular_L`, `SubmandibularL`, `Submand_L`, `Glnd_Submand_L`, `Left submandibular gland` |
| Submandibular gland right | `59802` | `FMA` | `3.2` | `Submandibular gland right`, `Submandibular_R`, `SubmandibularR`, `Submand_R`, `Glnd_Submand_R`, `Right submandibular gland` |
| Thyroid gland | `9603` | `FMA` | `3.2` | `Thyroid gland`, `Thyroid`, `Glnd_Thyroid` |
| Supraglottic part of larynx | `55476` | `FMA` | `3.2` | `Supraglottic Larynx`, `SupraglotticLarynx`, `Supraglottic part of larynx`, `Larynx_SG` |
| Glottis | `55414` | `FMA` | `3.2` | `Glottis`, `Larynx_Glottis` |
| Constrictor muscle of pharynx | `46620` | `FMA` | `3.2` | `Pharyngeal Constrictors`, `PharyngealConstrictors`, `Constrictor muscle of pharynx`, `Musc_Constrict` |
| Superior pharyngeal constrictor | `46621` | `FMA` | `3.2` | `Pharyngeal Constrictor Superior`, `Superior pharyngeal constrictor`, `Musc_Constrict_S` |
| Middle pharyngeal constrictor | `46622` | `FMA` | `3.2` | `Pharyngeal Constrictor Middle`, `Middle pharyngeal constrictor`, `Musc_Constrict_M` |
| Inferior pharyngeal constrictor | `46623` | `FMA` | `3.2` | `Pharyngeal Constrictor Inferior`, `Inferior pharyngeal constrictor`, `Musc_Constrict_I` |

### Thorax (24)

| Meaning | Code | Schema | SchemaVersion | Accepted Aliases |
|---|---|---|---|---|
| Aorta | `3734` | `FMA` | `3.2` | `Aorta` |
| Brachial plexus | `5906` | `FMA` | `3.2` | `Brachial plexus`, `BrachialPlexus`, `BrachialPlex` |
| Breast left | `321497` | `FMA` | `3.2` | `Breast_L`, `BreastL`, `Breast left`, `Left breast` |
| Breast right | `321496` | `FMA` | `3.2` | `Breast_R`, `BreastR`, `Breast right`, `Right breast` |
| Both breasts | `268893` | `FMA` | `3.2` | `Both breasts`, `Both_breasts`, `Both breast`, `Both_breast`, `Breasts` *(built-in composite)* |
| Bronchial tree | `26660` | `FMA` | `3.2` | `Bronchial tree`, `BronchialTree`, `PBT` |
| Main bronchus | `7405` | `FMA` | `3.2` | `Main bronchus`, `MainBronchus`, `Bronchus` |
| Esophagus | `7131` | `FMA` | `3.2` | `Esophagus` |
| Heart | `7088` | `FMA` | `3.2` | `Heart` |
| Anterior interventricular branch of LCA | `3862` | `FMA` | `3.2` | `LAD`, `Anterior interventricular branch of LCA`, `A_LAD`, `Left anterior descending` |
| Lung left | `7310` | `FMA` | `3.2` | `Lung_L`, `LungL`, `Lung left`, `Left lung` |
| Lung right | `7309` | `FMA` | `3.2` | `Lung_R`, `LungR`, `Lung right`, `Right lung` |
| Both lungs | `68877` | `FMA` | `3.2` | `Both lungs`, `Both_lungs`, `Both lung`, `Both_lung`, `Lungs` *(built-in composite)* |
| Pulmonary artery | `66326` | `FMA` | `3.2` | `Pulmonary artery`, `PulmonaryArtery`, `A_Pulmonary` |
| Superior vena cava | `4720` | `FMA` | `3.2` | `Superior vena cava`, `SuperiorVenaCava`, `SVC`, `V_VenaCava_S` |
| Inferior vena cava | `10951` | `FMA` | `3.2` | `Inferior vena cava`, `InferiorVenaCava`, `IVC`, `V_VenaCava_I` |
| Trachea | `7394` | `FMA` | `3.2` | `Trachea` |
| Chest wall | `50060` | `FMA` | `3.2` | `Chest wall`, `ChestWall` |
| Left lateral chest wall | `25559` | `FMA` | `3.2` | `Left Chest Wall`, `LeftChestWall`, `ChestWall_L`, `Chest_Wall_L`, `Left lateral chest wall` |
| Right lateral chest wall | `25558` | `FMA` | `3.2` | `Right Chest Wall`, `RightChestWall`, `ChestWall_R`, `Chest_Wall_R`, `Right lateral chest wall` |
| Set of ribs | `71331` | `FMA` | `3.2` | `Ribs`, `Set of ribs`, `Set of rips` |
| Set of left ribs | `264793` | `FMA` | `3.2` | `Ribs left`, `Ribs_L`, `RibsL`, `Set of left ribs` |
| Set of right ribs | `264792` | `FMA` | `3.2` | `Ribs right`, `Ribs_R`, `RibsR`, `Set of right ribs` |
| Great vessels of the heart | `T-D3219` | `SRT` | | `Great vessels`, `GreatVessels`, `GreatVes`, `Great vessels of the heart` |

### Abdomen & Bowel (19)

| Meaning | Code | Schema | SchemaVersion | Accepted Aliases |
|---|---|---|---|---|
| Duodenum | `7206` | `FMA` | `3.2` | `Duodenum` |
| Liver | `7197` | `FMA` | `3.2` | `Liver` |
| Pancreas | `7198` | `FMA` | `3.2` | `Pancreas` |
| Stomach | `7148` | `FMA` | `3.2` | `Stomach` |
| Left kidney | `7205` | `FMA` | `3.2` | `Kidney_L`, `KidneyL`, `Kidney left`, `Left kidney` |
| Right kidney | `7204` | `FMA` | `3.2` | `Kidney_R`, `KidneyR`, `Kidney right`, `Right kidney` |
| Both kidneys | `264815` | `FMA` | `3.2` | `Both kidneys`, `Both_kidneys`, `Both Kidney`, `Both_Kidney`, `Kidneys` *(built-in composite)* |
| Spleen | `7196` | `FMA` | `3.2` | `Spleen` |
| Gall bladder | `7202` | `FMA` | `3.2` | `Gall bladder`, `GallBladder`, `Gallbladder` |
| Portal vein | `66645` | `FMA` | `3.2` | `Portal vein`, `PortalVein` |
| Bowel | `7199` | `FMA` | `3.2` | `Bowel`, `Intestine` |
| Large bowel | `7201` | `FMA` | `3.2` | `Large bowel`, `LargeBowel`, `Bowel_Large`, `Large intestine` |
| Small bowel | `7200` | `FMA` | `3.2` | `Small bowel`, `SmallBowel`, `Bowel_Small`, `Small Bowel + Duodenum`, `SmallBowel+Duodenum` |
| Small bowel non-duodenum | `7200-7206` | `99VMS_STRUCTCODE` | `1.0` | `Small bowel non-duodenum`, `SmallBowelNonDuodenum`, `Small Bowel without Duodenum`, `SmallBowelWithoutDuodenum`, `SmallBowel_wo_Duod` |
| Sigmoid colon | `14548` | `FMA` | `3.2` | `Sigmoid`, `Sigmoid colon`, `SigmoidColon` |
| Colon | `14543` | `FMA` | `3.2` | `Colon` |
| Large bowel - ascending colon | `14545` | `FMA` | `3.2` | `Ascending colon`, `AscendingColon`, `Large bowel - ascending colon` |
| Transverse colon | `14546` | `FMA` | `3.2` | `Transverse colon`, `TransverseColon` |
| Large bowel - descending colon | `14547` | `FMA` | `3.2` | `Descending colon`, `DescendingColon`, `Large bowel - descending colon` |

### Pelvis (14)

| Meaning | Code | Schema | SchemaVersion | Accepted Aliases |
|---|---|---|---|---|
| Cauda equina | `52590` | `FMA` | `3.2` | `Cauda equina`, `CaudaEquina`, `Cauda` |
| Sacral plexus | `5909` | `FMA` | `3.2` | `Sacral plexus`, `SacralPlexus` |
| Seminal vesicle | `19386` | `FMA` | `3.2` | `Seminal vesicle`, `SeminalVesicle` |
| Proximal seminal vesicle | `19386_Proximal` | `99VMS_STRUCTCODE` | `1.0` | `Proximal seminal vesicle`, `ProximalSeminalVesicle` |
| Penile bulb | `19614` | `FMA` | `3.2` | `Penile bulb`, `PenileBulb` |
| Prostate | `9600` | `FMA` | `3.2` | `Prostate` |
| Rectum | `14544` | `FMA` | `3.2` | `Rectum` |
| Urinary bladder | `15900` | `FMA` | `3.2` | `Bladder`, `Urinary bladder`, `UrinaryBladder` |
| Anal canal | `15703` | `FMA` | `3.2` | `Anal canal`, `AnalCanal` |
| Urethra | `19667` | `FMA` | `3.2` | `Urethra` |
| Uterus | `17558` | `FMA` | `3.2` | `Uterus` |
| Femur head & neck left | `32843` | `FMA` | `3.2` | `Femur head & neck left`, `Femur Head and Neck Left`, `Femur_L`, `FemurL`, `FemoralHead_L`, `FemurHeadNeck_L` |
| Femur head & neck right | `32842` | `FMA` | `3.2` | `Femur head & neck right`, `Femur Head and Neck Right`, `Femur_R`, `FemurR`, `FemoralHead_R`, `FemurHeadNeck_R` |
| Set of femurs | `Femurs` | `99VMS_STRUCTCODE` | `1.0` | `Both femurs`, `Both_femurs`, `Both femur`, `Both_femur`, `Set of femurs`, `Femurs` *(built-in composite)* |

---

## Disclaimer

This Eclipse Scripting API (ESAPI) script is **NOT** a medical device and is provided **"AS IS"** without warranty of any kind. Whoever uses this script assumes **sole and full responsibility** for commissioning, testing, validating, and independently verifying all structure codes, meanings, and exported XML templates prior to any clinical use, and takes **sole and full responsibility for all clinical results**.

*Author: Xueyan Lu*

