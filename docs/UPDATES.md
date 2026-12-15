# Mises à jour intégrées

Purge suit la dernière version stable indiquée par GitHub Releases pour
`halerose/qingli`. Publiez la version en tant que release stable et marquez-la
comme dernière version. Joignez les installateurs compilés par le workflow
`release.yml` en conservant leurs noms, par exemple
`Purge-<version>-win-x64-Setup.exe`. GitHub fournit leur empreinte SHA-256 dans
les métadonnées de la release.

L’installateur propose l’anglais, le français et le chinois simplifié. La
[traduction chinoise d’Inno Setup 6.7.4](https://github.com/jrsoftware/issrc/blob/c2913c993858a781fcb455bac8b8949c1c366cb8/Files/Languages/Unofficial/ChineseSimplified.isl)
est incluse dans `installer/Languages` avec sa licence.

### Choisir le numéro de version

Partez de la dernière version stable publiée sur GitHub dans `halerose/qingli`.
Examinez tous les changements du lot et appliquez une seule hausse, celle du niveau
le plus élevé.

| Changement | Version suivante |
| --- | --- |
| Fonctionnalité majeure, changement d'architecture ou rupture de compatibilité | Incrémenter `X` et remettre `Y` et `Z` à zéro |
| Nouvelle fonctionnalité ou nouveau module rétrocompatible | Incrémenter `Y` et remettre `Z` à zéro |
| Correctif, petite optimisation ou ajustement compatible | Incrémenter `Z` |

Reportez le numéro `X.Y.Z` dans `PurgeWin.csproj` et dans la valeur par défaut
`MyAppVersion` de `installer/PurgeSetup.iss`. Rédigez les notes du lot dans
`docs/releases/X.Y.Z.md` et utilisez le tag `vX.Y.Z` pour la publication.

### Préparer les fichiers signés

Sur un poste Windows de signature, utilisez une exécution **réussie** de
`Build Windows installers`, le certificat de signature dans le magasin personnel,
Git et `gh` authentifié. Le numéro ci-dessous est l'identifiant de cette
exécution, pas celui du workflow. Travaillez dans un nouveau dossier vide :

```powershell
$runId = '<identifiant-de-l-execution>'
$repo = 'halerose/qingli'
$run = gh run view $runId --repo $repo --json headSha,conclusion,workflowName | ConvertFrom-Json
if ($LASTEXITCODE -ne 0 -or $run.conclusion -ne 'success' -or $run.workflowName -ne 'Build Windows installers') { throw 'Exécution invalide ou incomplète.' }
git clone "https://github.com/$repo.git" source
if ($LASTEXITCODE -ne 0) { throw 'Clone impossible.' }
Set-Location source
git checkout --detach $run.headSha
if ($LASTEXITCODE -ne 0 -or (git rev-parse HEAD) -ne $run.headSha) { throw 'Révision source incorrecte.' }
$version = ([xml](Get-Content -Raw PurgeWin.csproj)).Project.PropertyGroup.Version | Select-Object -First 1
if ($version -notmatch '^\d+\.\d+\.\d+$') { throw 'Version incorrecte.' }
$notes = "docs/releases/$version.md"
if (!(Test-Path -LiteralPath $notes -PathType Leaf)) { throw 'Notes de version manquantes.' }
$tagCommit = git rev-parse "refs/tags/v$version^{commit}"
if ($LASTEXITCODE -ne 0 -or $tagCommit -ne $run.headSha) { throw 'Le tag ne correspond pas à la révision compilée.' }
$output = Join-Path (Get-Location) 'release-files'
New-Item -ItemType Directory -Path $output | Out-Null
foreach ($arch in @('x64', 'ARM64', 'x86')) {
  $folder = Join-Path $output $arch
  gh run download $runId --repo $repo --name "Purge-Setup-win-$arch" --dir $folder
  if ($LASTEXITCODE -ne 0) { throw "Artifact manquant : $arch" }
  $name = "Purge-$version-win-$($arch.ToLower())-Setup.exe"
  $files = @(Get-ChildItem -LiteralPath $folder -File)
  if ($files.Count -ne 1 -or $files[0].Name -ne $name) { throw "Artifact inattendu : $arch" }
  Move-Item -LiteralPath $files[0].FullName -Destination (Join-Path $output $name)
}

$thumbprint = '<empreinte-du-certificat>'
$timestamp = '<URL-RFC3161-approuvee>'
$signTool = '<chemin-vers-signtool.exe-teste>'
$installers = @(Get-ChildItem -LiteralPath $output -Filter 'Purge-*-Setup.exe' -File | Sort-Object Name)
if ($installers.Count -ne 3) { throw 'Trois installateurs sont requis.' }
foreach ($file in $installers) {
  .\scripts\Sign-Installer.ps1 -Installer $file.FullName -CertificateThumbprint $thumbprint `
    -TimestampUrl $timestamp -SignToolPath $signTool
}
# Après les trois signatures et leurs vérifications, jamais avant :
$sums = foreach ($file in $installers) {
  '{0}  {1}' -f (Get-FileHash -LiteralPath $file.FullName -Algorithm SHA256).Hash.ToLowerInvariant(), $file.Name
}
Set-Content -LiteralPath (Join-Path $output 'SHA256SUMS.txt') -Value $sums -Encoding ascii

# Créez une release brouillon pour le tag correspondant, si elle n'existe pas.
gh release create "v$version" --repo $repo --draft --verify-tag --title "Purge v$version" --notes-file $notes
if ($LASTEXITCODE -ne 0) { throw 'Création du brouillon impossible ; vérifiez si la release existe déjà.' }
gh release upload "v$version" --repo $repo ($installers.FullName) (Join-Path $output 'SHA256SUMS.txt')
if ($LASTEXITCODE -ne 0) { throw 'Chargement des fichiers impossible.' }
```

Avant publication, confirmez que le tag `v$version` pointe sur `$run.headSha`,
téléchargez les quatre fichiers du brouillon dans un dossier vide et comparez
chaque empreinte de `SHA256SUMS.txt` à `Get-FileHash -Algorithm SHA256` pour le
fichier nommé. Vérifiez aussi les signatures et horodatages avec le SignTool
choisi (`signtool verify /pa /tw fichier.exe`, code de sortie 0). Publiez ensuite
le brouillon comme release stable et dernière version. Les métadonnées digest
de GitHub et `SHA256SUMS.txt` doivent correspondre aux fichiers **signés**.

Le script ne remplace l'original qu'après signature et vérification réussies ;
un avertissement SignTool est aussi traité comme un échec. Il ne modifie jamais
l'URL d'horodatage. Certaines combinaisons de SDK et d'endpoint HTTPS peuvent
être rejetées avec « Invalid Timestamp URL » : consultez la sortie et le chemin
de l'outil, puis testez un autre SDK avec `-SignToolPath` ou choisissez
explicitement un autre endpoint RFC 3161 approuvé par votre autorité. Ne
remplacez pas silencieusement HTTPS par HTTP. Validez le certificat et le
service d'horodatage réels avant une publication. Une signature valide permet
à Windows d’identifier l’éditeur ; SmartScreen peut encore avertir tant que la
réputation du fichier ou du certificat est insuffisante.

Les installations encore en v1.0.15 se mettent à niveau manuellement vers la
[v1.1.0](https://github.com/halerose/qingli/releases/tag/v1.1.0), qui rétablit les
mises à jour intégrées. Faites un clic droit sur l'icône Purge dans la zone de
notification Windows, puis choisissez **Quitter Purge**. Lancez l'installateur
avec la même architecture et le même mode d'installation.

Le dépôt étant privé, l’utilisateur configure l’accès dans **À propos → Accès
à GitHub**. Lors de la création du jeton à granularité fine sur GitHub, limitez-le
au dépôt `halerose/qingli` et accordez uniquement l’autorisation **Contents** en
lecture. Purge vérifie que le jeton peut lire les versions avant de l’enregistrer
dans le gestionnaire d’identifiants Windows. GitHub applique la portée et les
autorisations choisies. Le bouton **Supprimer le jeton** dans ce
même dialogue retire l’accès enregistré.

La version utilisée par la détection et la page « À propos » provient désormais
du binaire. Les formes `1.0.3` et `1.0.3.0` sont équivalentes ; une version
identique ou antérieure ne déclenche pas de proposition de mise à jour.

Le parcours est partagé entre la bannière et la page « À propos » :

1. Télécharger dans Purge, avec pourcentage et quantité reçue.
2. Annuler ou réessayer si nécessaire.
3. Vérifier la taille et l'empreinte SHA-256 fournie par GitHub.
4. Proposer « Redémarrer pour mettre à jour », au choix de l'utilisateur.
5. L'installateur attend que Purge se ferme, puis installe au même emplacement
   et rouvre Purge. Si le délai d'attente est dépassé, l'installation s'arrête.
   Le mode d'installation existant, les réglages et l'historique restent
   conservés. Le nettoyage en cours bloque l'action de redémarrage.

Un téléchargement vérifié est retrouvé à la prochaine ouverture. Il est
revérifié avant toute exécution. Aucun lien de téléchargement n'ouvre le
navigateur. Une erreur de lancement de l'installateur laisse Purge ouvert.

## Validation du 9 novembre 2026

- Deux tests de version échouaient avec le service d'origine ; ils passent
  après correction. La suite complète comporte 37 contrôles réussis.
- Tests HTTP simulés : versions identiques/anciennes, architecture absente,
  préversion, URL non autorisée, checksum invalide, concurrence, progression,
  cache, annulation, corruption, nouvelle tentative, perte réseau et refus
  de lancement de l'installateur.
- Téléchargement réel de l'installateur public 1.0.3 : 75 562 410 octets,
  empreinte SHA-256 validée, aucune exécution du fichier téléchargé.
- Test Inno Setup isolé : attente de sortie d'un processus, copie et relance
  d'une application témoin ; aucune entrée de désinstallation ni modification
  de Purge installé.
- Interface native : progression synchronisée, bouton de redémarrage, retour
  après échec simulé et version affichée contrôlés sur Windows x64.
- Publication locale x64 et compilation de l'installateur 1.0.4 réussies.
  ARM64/x86, UAC administratif réel et CI distante non exécutés dans cette tâche.

```powershell
dotnet run --project Tests/UpdateTests.csproj
# Après compilation Tests/UpdateHandoff.Test.iss avec Inno Setup :
.\scripts\Test-UpdateHandoff.ps1
```

Le paramètre MSBuild `UpdatePreview=true` inclut une simulation réservée aux
contrôles visuels, avec une version fictive plus récente et un téléchargement inerte. Elle ne peut
jamais installer de logiciel et n'est pas incluse dans la publication normale.
