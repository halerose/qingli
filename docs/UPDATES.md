# Mises à jour intégrées

Purge suit la dernière version stable indiquée par GitHub Releases pour
`halerose/qingli`. Publiez la version en tant que release stable et marquez-la
comme dernière version. Joignez les installateurs compilés par le workflow
`release.yml` en conservant leurs noms, par exemple
`Purge-1.0.16-win-x64-Setup.exe`. GitHub fournit leur empreinte SHA-256 dans
les métadonnées de la release.

Le dépôt étant privé, l’utilisateur configure l’accès dans **À propos → Accès
à GitHub**. Lors de la création du jeton à granularité fine sur GitHub, limitez-le
au dépôt `halerose/qingli` et accordez uniquement l’autorisation **Contents** en
lecture. Purge vérifie que le jeton peut lire les versions avant de l’enregistrer
dans le gestionnaire d’identifiants Windows. GitHub applique la portée et les
autorisations choisies. Le bouton **Supprimer le jeton** dans ce
même dialogue retire l’accès enregistré. Les installations dont la mise à
jour intégrée est désactivée doivent recevoir une première mise à niveau
manuelle.

La version utilisée par la détection et la page « À propos » provient désormais
du binaire. Les formes `1.0.3` et `1.0.3.0` sont équivalentes ; une version
identique ou antérieure ne déclenche pas de proposition de mise à jour.

Le parcours est partagé entre la bannière et la page « À propos » :

1. Télécharger dans Purge, avec pourcentage et quantité reçue.
2. Annuler ou réessayer si nécessaire.
3. Vérifier la taille et l'empreinte SHA-256 fournie par GitHub.
4. Proposer « Redémarrer pour mettre à jour », au choix de l'utilisateur.
5. Attendre la fermeture du processus, installer au même emplacement et rouvrir
   Purge. Le mode d'installation existant, les réglages et l'historique restent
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
