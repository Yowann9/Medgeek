# Licences des composants tiers

Medgeek n'embarque aucun binaire, ressource graphique, base de signatures, nom ou logo
provenant de UserDiag, Speccy, Winhance, Glary Utilities, AdwCleaner, Ninite ou OCCT.
Toutes les fonctions sont réimplémentées à partir des API Windows et des bibliothèques ci-dessous.

| Composant | Rôle | Licence | Utilisation dans Medgeek |
|---|---|---|---|
| [LibreHardwareMonitorLib](https://github.com/LibreHardwareMonitor/LibreHardwareMonitor) 0.9.6 | Capteurs (CPU, GPU, carte mère, RAM, disques, batterie, alimentation) | MPL 2.0 | Bibliothèque non modifiée, liée dynamiquement. Copyleft limité aux fichiers de la bibliothèque : notre code peut garder sa propre licence. |
| [PawnIO](https://github.com/namazso/PawnIO) 2.2.0 (installeur officiel) | Accès bas niveau aux capteurs (MSR, SMBus, Super I/O, SMU) | GNU GPL avec exception pour les programmes indépendants communiquant uniquement par IOCTL | Pas lié à Medgeek : l'installeur officiel non modifié (`PawnIO_setup.exe`, empreinte SHA-256 vérifiée) est livré dans `tools/`, exécuté en silence pour la session puis désinstallé. Medgeek ne communique avec le pilote que par IOCTL (via LibreHardwareMonitorLib). Sources : lien ci-contre. |
| [System.Management](https://www.nuget.org/packages/System.Management) 10.x | Requêtes WMI / CIM | MIT (Microsoft) | Bibliothèque non modifiée (dépendance de LibreHardwareMonitorLib). |
| [CommunityToolkit.Mvvm](https://github.com/CommunityToolkit/dotnet) 8.3.2 | Base MVVM | MIT (.NET Foundation) | Bibliothèque non modifiée. |
| [QuestPDF](https://www.questpdf.com) 2024.12.3 | Rapports PDF | QuestPDF Community License (gratuite pour les entreprises sous 1 M$ de chiffre d'affaires annuel — CLIC 58 est éligible) | Bibliothèque non modifiée. |
| [System.Diagnostics.EventLog](https://www.nuget.org/packages/System.Diagnostics.EventLog) 8.0.1 | Lecture des journaux d'événements | MIT (Microsoft) | Bibliothèque non modifiée. |
| [Vortice.Windows](https://github.com/amerkoleci/Vortice.Windows) 3.8.3 (Direct3D11, D3DCompiler, DXGI) + SharpGen.Runtime | Charge GPU des stress tests (Direct3D 11) | MIT | Bibliothèques non modifiées. Le compilateur HLSL utilisé est celui de Windows (d3dcompiler_47.dll). |
| [System.ServiceProcess.ServiceController](https://www.nuget.org/packages/System.ServiceProcess.ServiceController) 8.0.1 | Arrêt / redémarrage de Windows Update pendant le nettoyage | MIT (Microsoft) | Bibliothèque non modifiée. |
| winget (App Installer) | Installation des logiciels | MIT (Microsoft) | Outil de Windows appelé en ligne de commande, non redistribué. Installé sur demande depuis sa page officielle GitHub s'il manque. |
| [xUnit](https://github.com/xunit/xunit) 2.9.2 | Tests unitaires (non livré) | Apache 2.0 | Outil de développement uniquement. |
| [Microsoft.NET.Test.Sdk](https://github.com/microsoft/vstest) | Tests unitaires (non livré) | MIT | Outil de développement uniquement. |
| .NET 8 / WPF | Environnement d'exécution, embarqué dans l'exe | MIT | Publication autonome. |

## Prévus dans les étapes suivantes (à confirmer au moment de leur ajout)

| Composant | Étape | Licence |
|---|---|---|
| [ComputeSharp](https://github.com/Sergio0694/ComputeSharp) | 6 — stress test GPU | MIT |
