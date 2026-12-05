# Tester l'étape 1 sur un vrai PC

## 1. Récupérer l'exe

1. Sur GitHub : dépôt **Medgeek** → onglet **Actions** → dernière exécution « Compilation » (coche verte).
2. En bas de la page, télécharger l'artefact **Medgeek-win-x64** (zip).
3. Dézipper sur la clé USB : vous obtenez `Medgeek.exe` et le dossier `tools`.

> Windows SmartScreen peut afficher « Windows a protégé votre ordinateur » : l'exe n'est pas
> encore signé. Cliquer sur « Informations complémentaires » → « Exécuter quand même ».

## 2. Préparer le pilote de capteurs (une seule fois, sur le PC de l'atelier)

1. Dans un terminal administrateur : `winget install namazso.PawnIO`
2. Lancer `Medgeek.exe` → **Paramètres** → **Importer le pilote depuis ce PC**.
   `PawnIO.sys` est copié dans `tools\` sur la clé.
3. Vous pouvez ensuite désinstaller PawnIO de ce PC si vous le souhaitez
   (`winget uninstall namazso.PawnIO`) : la clé est autonome.
4. Relancer Medgeek.

## 3. Ce qu'il faut vérifier

| Test | Résultat attendu |
|---|---|
| Lancement | Demande UAC, puis fenêtre sombre en moins de 3 s |
| Accueil | Modèle du PC en titre, 4 tuiles (température CPU/GPU, charge, puissance CPU) qui bougent chaque seconde |
| Composants | Cartes Système, Processeur, Carte mère/BIOS, Mémoire (une ligne par barrette), Carte graphique (VRAM correcte même > 4 Go), Stockage (SSD/HDD, NVMe/SATA, volumes), Écrans, Réseau, Audio, Batterie (portable) |
| Copier la fiche | Coller dans le Bloc-notes : texte propre, une ligne par composant |
| Copier pour une annonce | Même texte, sans le nom du PC |
| Capteurs | Groupes par composant, voyants colorés, min/max, courbes. Filtres Températures / Fréquences / … |
| Seuils | Paramètres → baisser « Critique » CPU à 40 → Enregistrer → la température CPU passe en rouge. Rétablir ensuite. |
| Pilote retiré | Fermer Medgeek, puis dans un terminal admin : `sc query MedgeekPawnIO` → « Le service spécifié n'existe pas ». Le dossier `C:\ProgramData\Medgeek\driver` est vide. |
| Sans pilote | Renommer `tools\PawnIO.sys` → au lancement, bandeau orange explicatif ; GPU, disques et batterie restent affichés. |

## 4. À me remonter

- Une capture de l'onglet **Capteurs** (avec le CPU et la carte mère dépliés).
- Le fichier `logs\medgeek-AAAA-MM-JJ.log` de la clé si quelque chose ne va pas.
- Le modèle de CPU / carte mère / GPU testés (Intel, AMD, portable, fixe…).
- Si **Intégrité de la mémoire** (Sécurité Windows → Sécurité de l'appareil → Isolation du noyau)
  est activée sur le PC : est-ce que le pilote se charge quand même ?

## Limites connues de l'étape 1

- Les **timings RAM** (CL-tRCD-tRP…) ne sont pas encore affichés : la lecture SPD détaillée arrive
  avec le module Diagnostic.
- La **fréquence turbo max** du CPU n'est pas dans la fiche (WMI ne donne que la fréquence de base) ;
  elle est visible en direct dans Capteurs.
- Les ventilateurs de beaucoup de **portables** ne sont pas lisibles (même HWiNFO ne les voit pas toujours).
