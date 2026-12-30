# CoreSkip

Un lanceur pour Windows qui empêche tes applications d'utiliser un cœur de processeur que tu soupçonnes d'être défaillant.

![La page Mes applications, avec les threads bloqués en rouge en bas à gauche](captures/applications.png)

## À quoi ça sert

Quand un seul cœur du processeur est instable, les applications qui passent dessus peuvent planter au hasard. Ce lanceur leur interdit ce cœur et les laisse tourner sur tous les autres, en attendant une vraie réparation.

Il a été créé pour un PC dont le cœur 6 était suspect, et s'appelait « Lanceur sans cœur 6 » jusqu'à la version 2.4. Il s'adapte à chaque processeur, et rien n'est bloqué tant que tu n'as pas choisi.

## Ce qu'il fait

- **S'adapte au processeur** : nombre de cœurs, un ou deux threads par cœur, cœurs performants et économes des Intel récents.
- **Protège toutes les applications**, même celles ouvertes sans passer par lui. Il vérifie les programmes chaque seconde.
- **Règle chaque appli à part** : un clic droit permet de choisir les cœurs qu'elle peut utiliser. Les cœurs bloqués pour toutes les applis le restent.
- **Trouve tes applications tout seul** : menu Démarrer, Microsoft Store, Steam et Epic Games. Les nouvelles s'ajoutent après leur installation.
- **Les range** en trois groupes : toujours allumées (Discord, Steam…), applications et jeux, outils Windows. Un clic droit permet de les déplacer. Tu peux aussi avoir des favoris et retrouver les applis récentes. Les jeux Steam ont leur jaquette.
- **Teste chaque cœur, thread par thread**, avec huit types de calculs dont le résultat est connu. Compte 3 ou 25 minutes environ sur 8 cœurs. S'il trouve un seul cœur en erreur, il propose de le bloquer.
- **Liste les plantages** des 30 derniers jours, avec leur cause probable et si la protection était active.
- **Parle français et anglais**, selon la langue de Windows ou ton choix dans Réglages.
- **Reste discret** près de l'horloge et peut démarrer avec Windows, en administrateur si tu veux.

### Test des cœurs

Chaque thread est testé seul, puis avec son voisin, puis par à-coups. Chaque case correspond à un type de calcul, et le détail d'un cœur montre lequel a échoué, et sur quel thread. Tu peux aussi tester un seul cœur.

![Le test des cœurs, avec une erreur sur le thread 5](captures/test-des-coeurs.png)

*L'erreur du thread 5 est simulée pour montrer l'affichage.*

### Plantages

Windows garde une trace des programmes qui plantent. Cette page la traduit en phrases simples. Si une appli plante autant avec la protection active, le cœur bloqué n'est sans doute pas en cause.

![La page Plantages, avec trois programmes](captures/plantages.png)

*Ces plantages sont inventés pour montrer l'affichage.*

### Réglages

![Les réglages, avec les threads 12 et 13 bloqués](captures/reglages.png)

## Installation

Il faut Windows 64 bits avec .NET Framework 4.6 ou plus récent, déjà présent dans Windows 10 et 11.

1. Télécharge [CoreSkip-Setup.exe](https://github.com/Miiinxss/CoreSkip/releases/latest/download/CoreSkip-Setup.exe) et ouvre-le.
2. Clique sur **Installer**, puis sur **Ouvrir CoreSkip**.
3. Lance le test des cœurs pour trouver le cœur en erreur, ou choisis toi-même les threads à bloquer dans Réglages.

![L'installateur](captures/installation.png)

CoreSkip s'installe pour toi seul, sans droits d'administrateur. Il se désinstalle depuis les paramètres de Windows, et tu peux garder tes réglages. L'installateur est fabriqué par GitHub à partir du code de ce dépôt. Il n'est pas signé : Windows peut afficher un avertissement à la première ouverture.

### Le fabriquer soi-même

Clique sur **Code > Download ZIP**, extrais le dossier, puis lance dans un terminal ouvert dans ce dossier :

```powershell
powershell -ExecutionPolicy Bypass -File .\compiler.ps1
```

Tu obtiens `CoreSkip.exe`, qui marche aussi sans installation, et `CoreSkip-Setup.exe`. Les réglages sont enregistrés dans des fichiers `.txt` à côté du programme.

### Ajouter une langue

L'appli existe en français et en anglais. Pour une autre langue, copie `langues/en.lang` sous le nom `es.lang`, `de.lang`… et remplace le texte après la tabulation sur chaque ligne. Garde les `{0}` tels quels, puis relance `compiler.ps1`.

## Limites à connaître

- **Il contourne le problème, il ne répare pas le processeur.** Un cœur défaillant relève du BIOS ou de la garantie.
- Sans le mode administrateur, les programmes ouverts en administrateur ne sont pas protégés. Certains programmes de Windows ne peuvent pas l'être. La liste est dans Réglages.
- Une application ouverte hors du lanceur peut toucher le cœur bloqué pendant une seconde environ.
- Windows n'indique pas sur quel cœur une appli a planté. La page Plantages donne des indices, pas une preuve. Elle ne connaît la protection que depuis la version 2.3, et ne sait pas si une appli ouverte en administrateur était vraiment protégée.
- Les processeurs ARM (Snapdragon) ne sont pas prévus.
- Un jeu protégé par un anti-triche peut refuser le réglage de ses cœurs. La liste dans Réglages l'indique alors.
- Au-delà de 64 threads, seul le groupe de threads du lanceur est géré.
- « Démarrer en administrateur » place une copie du programme dans Program Files et crée une tâche planifiée. Désactiver l'option retire les deux.
- Un test sans erreur ne prouve pas que le processeur est sain. Des plantages peuvent aussi venir de la mémoire, d'un pilote ou de l'application.
- Le test peut faire redémarrer un PC instable : enregistre ton travail avant.
- Il n'a été essayé que sur un seul PC, sous Windows 11. Les autres processeurs ont seulement été simulés. Le lancement de jeux Steam et Epic n'a pas encore été vérifié.

## Les fichiers

| Fichier | Rôle |
|---|---|
| `Moteur.cs` | Réglages, blocage des threads, recherche et lancement des applications |
| `Fenetre.cs`, `Fenetre.xaml` | Interface |
| `Test.cs` | Calculs et déroulement du test des cœurs |
| `PageTest.cs` | Page du test des cœurs |
| `PageJournal.cs` | Lecture des plantages et page Plantages |
| `Processeur.cs` | Détection des cœurs |
| `Regles.cs` | Cœurs choisis pour chaque appli |
| `Demarrage.cs` | Démarrage en administrateur |
| `Langue.cs`, `langues/` | Traductions |
| `installateur/` | Installation et désinstallation |
| `compiler.ps1` | Fabrique `CoreSkip.exe` et `CoreSkip-Setup.exe` |
| `.github/workflows/` | Fabrique et publie l'installateur sur GitHub |

Le code a été écrit avec l'aide de Claude, l'IA d'Anthropic.
