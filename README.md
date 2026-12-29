# Lanceur sans cœur 6

Un lanceur pour Windows qui empêche tes applications d'utiliser un cœur de processeur que tu soupçonnes d'être défaillant.

![La page Mes applications, avec les threads bloqués en rouge en bas à gauche](captures/applications.png)

## À quoi ça sert

Quand un seul cœur du processeur est instable, les applications qui passent dessus peuvent planter au hasard. Ce lanceur leur interdit ce cœur et les laisse tourner sur tous les autres, en attendant une vraie réparation.

Il a été créé pour un processeur à 8 cœurs et 16 threads dont le cœur 6 (threads 12 et 13) était suspect, d'où son nom. Tu peux bloquer d'autres threads dans les réglages.

## Ce qu'il fait

- **Protège toutes les applications**, même celles ouvertes sans passer par lui. Il vérifie les programmes chaque seconde.
- **Trouve tes applications tout seul** : menu Démarrer, Microsoft Store, Steam et Epic Games. Les nouvelles s'ajoutent après leur installation.
- **Les range** en trois groupes : toujours allumées (Discord, Steam…), applications et jeux, outils Windows. Un clic droit permet de les déplacer.
- **Teste chaque cœur, thread par thread**, avec huit types de calculs dont le résultat est connu. Compte 3 ou 25 minutes environ sur 8 cœurs.
- **Liste les plantages** des 30 derniers jours, avec leur cause probable et si la protection était active.
- **Reste discret** près de l'horloge et peut démarrer avec Windows.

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

Il faut Windows 64 bits avec .NET Framework 4.6 ou plus récent, déjà présent dans Windows 10 et 11. Rien d'autre à installer : le lanceur se compile avec l'outil fourni par Windows.

1. Clique sur **Code > Download ZIP**, puis extrais le dossier.
2. Ouvre un terminal dans ce dossier et lance :

   ```powershell
   powershell -ExecutionPolicy Bypass -File .\compiler.ps1
   ```

3. Ouvre `LanceurSansCoeur6.exe`.
4. **Va dans Réglages et choisis les threads à bloquer.** Par défaut, ce sont les threads 12 et 13.

Les réglages sont enregistrés dans des fichiers `.txt` à côté du programme.

## Limites à connaître

- **Il contourne le problème, il ne répare pas le processeur.** Un cœur défaillant relève du BIOS ou de la garantie.
- Sans le mode administrateur, les programmes ouverts en administrateur ne sont pas protégés. Certains programmes de Windows ne peuvent pas l'être. La liste est dans Réglages.
- Une application ouverte hors du lanceur peut toucher le cœur bloqué pendant une seconde environ.
- Windows n'indique pas sur quel cœur une appli a planté. La page Plantages donne des indices, pas une preuve. Elle ne connaît la protection que depuis la version 2.3, et ne sait pas si une appli ouverte en administrateur était vraiment protégée.
- Un test sans erreur ne prouve pas que le processeur est sain. Des plantages peuvent aussi venir de la mémoire, d'un pilote ou de l'application.
- Le test peut faire redémarrer un PC instable : enregistre ton travail avant.
- Il n'a été essayé que sur un seul PC, sous Windows 11. Le lancement de jeux Steam et Epic n'a pas encore été vérifié.

## Les fichiers

| Fichier | Rôle |
|---|---|
| `Moteur.cs` | Réglages, blocage des threads, recherche et lancement des applications |
| `Fenetre.cs`, `Fenetre.xaml` | Interface |
| `Test.cs` | Calculs et déroulement du test des cœurs |
| `PageTest.cs` | Page du test des cœurs |
| `PageJournal.cs` | Lecture des plantages et page Plantages |
| `compiler.ps1` | Fabrique `LanceurSansCoeur6.exe` |

Le code a été écrit avec l'aide de Claude, l'IA d'Anthropic.
