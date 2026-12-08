# Disques, exploration et Corbeille

Le sélecteur global « Tous les disques / disque précis » s'applique aux analyses,
compteurs, résultats, actions de nettoyage et à la Corbeille. Le choix est conservé.
Changer de disque annule les anciennes analyses, efface les sélections et réutilise
les résultats déjà disponibles. Une fin d'analyse tardive ne peut pas remplacer
le périmètre courant. Un disque déconnecté ne devient jamais implicitement « Tous ».
Les exclusions sont également vérifiées avant déplacement vers la Corbeille.

Dans **Vue d'ensemble**, ouvrez **Explorer l'espace disque** pour afficher la
carte en lecture seule. La page défile verticalement et propose une liste
accessible même pour les petites tuiles, une recherche locale, un tri et des
catégories. À la racine, le récapitulatif affiche la capacité du
périmètre, l'espace disponible et l'espace utilisé indiqué par Windows. La carte
et les catégories représentent les tailles de fichiers relevées par l’analyse
rapide. Les valeurs affichées sont arrondies au supérieur dans leur unité.
La différence positive entre espace utilisé et tailles relevées figure au-dessus
de la carte. La taille des tuiles et le tri utilisent les tailles en octets.
Un clic ou une activation au clavier ouvre le dossier. L’infobulle indique le
nom complet et la taille, y compris sur les petites tuiles. Les éléments sans
tuile sont accessibles dans la liste sous la carte.
Les limites de profondeur, de temps et de nombre d'entrées, les éléments ignorés
et la comptabilisation du système de fichiers peuvent contribuer à cet écart.

Quand vous ouvrez un dossier, le fil de navigation se déplace pour afficher son
dernier segment si le chemin dépasse la largeur disponible. L'animation suit
le réglage Windows. Placez le pointeur sur le fil et maintenez **Maj** en
tournant la molette pour revoir les segments précédents. Le bouton **Dossier
parent** remonte d'un niveau et restaure la position de défilement précédente.

## Croissance des dossiers

Dans **Vue d'ensemble**, sélectionnez un disque disponible, puis cliquez sur
**Analyser les dossiers** dans **Croissance des dossiers**. Le bouton est
désactivé dans le périmètre global, pendant l'analyse et pendant le nettoyage.
La première analyse exploitable enregistre une référence locale. Relancez
l'analyse plus tard pour voir jusqu'à dix dossiers ayant le plus grandi.

Chaque référence correspond au même volume, au même chemin racine et aux mêmes
exclusions. Les emplacements système, les exclusions, les liens et les fichiers
cloud spéciaux sont ignorés. Lors d'une comparaison réussie, un dossier
temporairement impossible à mesurer conserve sa dernière mesure exploitable.
Les dates de référence peuvent donc différer selon le dossier. La référence
est conservée si l'analyse est annulée, échoue, dépasse la limite d'énumération
à la racine ou ne trouve aucun dossier comparable.

## Corbeille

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

Dans PowerShell, depuis la racine du projet, la sonde ouvre une fenêtre WinUI
isolée avec un lecteur de test temporaire. Elle vérifie les tuiles, les arrondis,
le focus clavier, le filtrage, la recherche, le retour dossier par dossier et
le défilement du fil de navigation d'un chemin imbriqué.
Les données fictives totalisent 6,317 Go relevés pour un écart estimé de 245 Go.

```powershell
dotnet run --project Tests/UpdateTests.csproj -v quiet
.\scripts\Test-DiskMap.ps1
```

Les captures, le rapport de la sonde et le relevé des clics se trouvent dans
`artifacts/disk-map-layout/probe-profile`. L’option `-HostSummary` ajoute les
totaux d’une analyse rapide en lecture seule du volume C: dans
`disk-map-host-summary.json`.
