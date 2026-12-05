# Disques, exploration et Corbeille

Le sélecteur global « Tous les disques / disque précis » s'applique aux analyses,
compteurs, résultats, actions de nettoyage et à la Corbeille. Le choix est conservé.
Changer de disque annule les anciennes analyses, efface les sélections et réutilise
les résultats déjà disponibles. Une fin d'analyse tardive ne peut pas remplacer
le périmètre courant. Un disque déconnecté ne devient jamais implicitement « Tous ».
Les exclusions sont également vérifiées avant déplacement vers la Corbeille.

La vue d'exploration propose un défilement unique, une liste accessible même pour
les petites tuiles, une recherche locale, un tri, des catégories, des boutons
d'entrée dans les dossiers, un fil de navigation et un retour à la position précédente.
Elle reste en lecture seule. À la racine, le récapitulatif affiche la capacité du
périmètre, l'espace disponible et l'espace utilisé indiqué par Windows. La carte
et les catégories représentent les tailles de fichiers relevées par l'analyse
rapide. « ≈ » signale une mesure partielle ou un écart estimé. La différence
positive entre espace utilisé et tailles relevées figure au-dessus de la carte.
Les limites de profondeur, de temps et de nombre d'entrées, les éléments ignorés
et la comptabilisation du système de fichiers peuvent contribuer à cet écart.

« Vider la Corbeille après nettoyage » est désactivé par défaut. L'option figure
dans Réglages, la confirmation de nettoyage et le menu Corbeille. Après un nettoyage
ayant déplacé des éléments, elle vide définitivement toute la Corbeille des volumes
concernés, anciens éléments compris. Le texte et l'historique distinguent ce cas
d'un déplacement restaurable. Le nettoyage planifié respecte également cette option.
Le résultat du nettoyage indique le nombre d'éléments ignorés et le premier
motif, notamment en cas de déplacement annulé, échoué ou partiel.
Les chemins et motifs sont enregistrés localement, jusqu'à 50 par nettoyage.
La liste Historique dans Réglages affiche un résumé de chaque nettoyage.
Le menu Corbeille permet d'ouvrir Windows, demander une restauration du périmètre,
choisir individuellement dans Windows ou confirmer un vidage définitif.

Les versions de l'exécutable et de l'assembly sont dérivées de la version du projet :
les anciennes valeurs explicites 1.0.4.0 ont été supprimées. Le contrôle de démarrage
des scripts local et CI vérifie aussi la version attendue avant lancement.

## Validation locale de la version 1.0.5 (9 novembre 2026)

- 65 tests automatiques réussis : mise à jour, chemins, exclusions, annulation,
  exploration, collections et simulation du vidage limité aux volumes sélectionnés.
- 9 contrôles d'intégration réussis sur les vrais scans « Tous », C: et E: :
  résultats cloisonnés, sélections effacées, ancienne analyse rejetée, cache réutilisé,
  vidage automatique désactivé par défaut.
- Interface native x64 : changement de disque, compteurs, défilement à la molette
  au-dessus de la carte, liste, entrée dans un dossier, recherche et retour à la
  position précédente (975 px après correction du recalcul de disposition), menu Corbeille et
  confirmation de vidage inspectée puis annulée, réglage initial décoché.
- Deux fichiers jetables créés uniquement pour le test, dont un de zéro octet,
  déplacés vers la Corbeille puis restaurés avec vérification du contenu.
  La restauration du test ciblait leurs chemins exacts.
- Publication x64 et compilation Inno Setup terminées ; exécutable et assembly
  vérifiés en 1.0.5.0 ; démarrage du binaire final avec fenêtre réactive réussi.

Aucun nettoyage ni vidage de Corbeille de l'utilisateur n'a été exécuté.
Le vidage réel reste non testé de bout en bout ; son appel natif est couvert par
simulation. Les architectures ARM64/x86, les conflits de restauration Windows,
les thèmes/langues et toutes les tailles de fenêtre ne sont pas intégralement
validés. Les avertissements MVVM Toolkit préexistants subsistent.
L'installateur est généré localement ; il n'a pas été installé ni publié.

Preuves locales ignorées par Git : `artifacts/scope-tests.log`,
`artifacts/ux-preview/probe-profile/scope-probe.json`,
`artifacts/ux-1.0.5/` (captures, binaire, installateur et SHA256SUMS).
Le profil et les outils de sonde sont activés uniquement avec `-p:UxTest=true` ;
le paquet final est construit avec `UxTest=false` et `UpdatePreview=false`.

## Reproduire la carte avec une couverture partielle

Dans PowerShell, depuis la racine du projet, utiliser un profil de test dédié.
La sonde emploie trois entrées fictives pour obtenir 6,317 Go relevés et un écart
estimé de 245 Go. Elle vérifie les catégories, les trois langues, le filtrage,
la recherche et l'ouverture d'un dossier dans la fenêtre WinUI.

```powershell
dotnet run --project Tests/UpdateTests.csproj -v quiet
dotnet build PurgeWin.csproj -c DiskMapProbe -r win-x64 -p:Platform=x64 -p:UxTest=true
$env:PURGE_TEST_DATA_ROOT = Join-Path $PWD 'artifacts/disk-map/probe-profile'
New-Item -ItemType Directory -Path $env:PURGE_TEST_DATA_ROOT -Force | Out-Null
@{ SelectedDrive = 'C:\'; Language = 'zh'; Appearance = 'dark' } | ConvertTo-Json |
    Set-Content -Encoding UTF8 (Join-Path $env:PURGE_TEST_DATA_ROOT 'settings.json')
$probe = Get-ChildItem bin/x64/DiskMapProbe -Recurse -Filter Purge.exe | Select-Object -First 1
Start-Process -FilePath $probe.FullName -ArgumentList '--selftest', '--disk-map-probe' -WindowStyle Hidden -Wait
Get-Content (Join-Path $env:PURGE_TEST_DATA_ROOT 'disk-map-probe.txt')
```

Le rapport et les captures `disk-map-zh.png`, `disk-map-en.png` et
`disk-map-fr.png` sont écrits dans ce profil. L'option
`--disk-map-host-summary` ajoute les totaux d'une analyse rapide en lecture
seule du volume C: dans `disk-map-host-summary.json`.
