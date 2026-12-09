# Medgeek

Boîte à outils de maintenance Windows tout-en-un pour les interventions de **CLIC 58** :
diagnostic, fiche matérielle et capteurs, nettoyage, debloat, anti-adware, installation de
logiciels, stress tests et rapport client — dans une seule application portable.

- C# / .NET 8, interface WPF (thème sombre)
- Un seul `Medgeek.exe`, autonome, lançable depuis une clé USB sans installation
- Droits administrateur requis (manifeste `requireAdministrator`)
- Windows 10 22H2 et Windows 11 (x64)

## Avancement

| Étape | Contenu | État |
|---|---|---|
| 1 | Squelette, navigation, Composants & capteurs temps réel | ✅ livré |
| 2 | Diagnostic + rapport PDF | ✅ livré |
| 3 | Nettoyage + installation de logiciels | ✅ livré |
| 4 | Debloat (avec annulation par séance) | ✅ livré |
| 5 | Anti-adware (règles JSON, heuristiques, Defender, quarantaine) | ✅ livré |
| 6 | Stress tests CPU / RAM / GPU avec arrêt automatique | ✅ livré |
| 6 bis | Benchmark 3D façon Time Spy (score graphique / processeur / global, classement des PC) | ✅ livré |
| 7 | Assistant « Intervention complète », finitions | à venir |

## Récupérer l'exe

Chaque envoi sur `main` déclenche une compilation sur un serveur Windows de GitHub :
onglet **Actions** → dernière exécution « Compilation » → artefact **Medgeek-win-x64**.

Guide de test de l'étape en cours : [docs/TESTER-ETAPE-1.md](docs/TESTER-ETAPE-1.md).

## Organisation de la clé USB

```
Medgeek.exe
settings.json        (créé au premier lancement : coordonnées, seuils…)
tools/PawnIO.sys     (pilote de capteurs, voir tools/LISEZMOI.txt)
logs/                (journal technique)
Clients/             (dossiers d'intervention — à partir de l'étape 2)
```

Sur le PC du client, Medgeek n'écrit que dans `C:\ProgramData\Medgeek\` (pilote temporaire,
puis sauvegardes et quarantaine dans les étapes suivantes), pour que toute restauration reste
possible après le retrait de la clé.

## Structure du code

```
src/Medgeek.Core       logique pure (modèles, seuils, réglages, mise en forme) — testée
src/Medgeek.Hardware   WMI, capteurs (LibreHardwareMonitorLib + API GPU de Windows), pilote PawnIO temporaire
src/Medgeek.Diagnostic contrôles en lecture seule (Windows, disques, écrans bleus, journaux, pilotes, démarrage, sécurité, matériel) + SFC/DISM
src/Medgeek.Cleanup    fichiers inutiles, démarrage, désinstallation, registre prudent (sauvegarde .reg)
src/Medgeek.Installer  catalogue, packs et installations silencieuses via winget
src/Medgeek.Reporting  rapports PDF clients (QuestPDF)
src/Medgeek.App        interface WPF (MVVM, CommunityToolkit.Mvvm)
tests/Medgeek.Core.Tests
```

Licences des composants : [LICENCES.md](LICENCES.md).

## Debloat : comment l'annulation fonctionne

Avant chaque modification, Medgeek enregistre l'état d'origine dans
`C:\ProgramData\Medgeek\Backups\Debloat\<date-heure>\annulation.json` (sur le PC du client,
pour que l'annulation reste possible sans la clé) :

- **registre** : valeur et type d'origine, ou « n'existait pas » (supprimée à l'annulation,
  ainsi que les clés créées par Medgeek si elles sont restées vides) ;
- **services** : type de démarrage d'origine (y compris « automatique différé ») ;
- **tâches planifiées** : activée ou non ;
- **applications du Store** : retirées pour l'utilisateur seulement ; leurs fichiers restent dans
  Windows et l'annulation les réinscrit à l'identique (secours : réinstallation depuis le Microsoft Store via winget).

Un point de restauration Windows est aussi créé avant la première modification de la séance.
Les services vitaux (Defender, Windows Update, réseau, audio…) sont protégés dans le code :
aucun catalogue ne peut les désactiver.

## Anti-adware

- **Règles** : `data\regles-adware.json` (créé au premier lancement, modifiable sans recompiler) —
  programmes, éditeurs, dossiers, clés, tâches, services, démarrage, extensions. Règles écrites pour Medgeek.
- **Heuristiques** : raccourcis de navigateur avec adresse imposée, stratégies de navigateur
  (« Géré par votre organisation », extensions forcées), proxy, fichier hosts, exécutables non signés
  lancés au démarrage depuis AppData/Temp, tâches planifiées suspectes.
- **Microsoft Defender** : état, mise à jour des signatures, analyse rapide, menaces actives.
- **Liste blanche** : `data\liste-blanche-adware.json` (« Ne plus signaler » l'alimente).
- **Quarantaine** : `C:\ProgramData\Medgeek\Quarantine\<date-heure>\` — fichiers déplacés, registre exporté
  en .reg, tâches exportées en XML, services désactivés (pas supprimés), raccourcis sauvegardés.
  « Tout restaurer » remet chaque élément. Les programmes, eux, sont désinstallés par leur désinstalleur officiel.

## Stress tests

- **Processeur** : calcul vectoriel (AVX/AVX2 si disponibles, chauffe maximale) ou scalaire, sur tous les cœurs ;
  chaque calcul est refait et comparé : un résultat différent = système instable.
- **Mémoire** : jusqu'à 70 % de la RAM libre (toujours 1,5 Go ou 10 % laissés à Windows), motifs écrits puis relus.
- **Carte graphique** : calcul Direct3D 11 (Vortice, MIT) sur la carte la mieux dotée, par lots courts (jamais de plantage du pilote).
- **VRAM** : jusqu'à 75 % de la mémoire de la carte remplie de motifs puis relue par la carte elle-même.
- **Erreurs WHEA** surveillées en direct ; **charge variable** (pics) ; données **petites** ou **grandes** ; cœur fautif identifié ;
  préréglages (Processeur, Mémoire, Carte graphique, VRAM, Alimentation, PC complet) ; graphiques ; rapport .txt + relevés .csv dans `logs\stress`.
- **Arrêt automatique obligatoire** : température processeur / carte graphique (95 / 90 °C par défaut, `settings.json`),
  capteur muet 10 s, erreur de calcul, erreur mémoire, erreur GPU, durée maximale (60 min).
  Sans température lisible, le test refuse de démarrer.
- Détection de la baisse de fréquence sous charge (throttling) → refroidissement à vérifier.
