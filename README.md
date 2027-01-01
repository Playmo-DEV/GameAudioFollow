# GameAudioFollow

Application Windows (zone de notification) qui **observe la sortie audio par défaut de Windows et envoie le son des jeux vers la sortie qui correspond** :

- Windows sur *Haut-parleurs (G560)* : les jeux vont sur *Haut-parleurs (G560)* ;
- Windows sur une sortie GoXLR (*System*, *Chat*…) : les jeux vont sur *Game (TC-HELICON GoXLR)*, jamais sur System, Chat ou une autre sortie GoXLR.

Elle ne modifie jamais :

- la sortie par défaut de Windows (elle sert uniquement de **signal**) ;
- les autres applications (Discord, navigateur, Spotify…) ;
- les entrées audio et le micro.

**Installer** : télécharge `GameAudioFollow-Setup-*.exe` dans les *Releases* du dépôt (Windows 10 1803+ ou Windows 11, sans droits administrateur). L'exe n'est pas signé : Windows peut afficher un avertissement. Pour compiler toi-même, voir le § 6 et [DEVELOPPEUR.md](DEVELOPPEUR.md).

---

## 1. Les API Windows en jeu

| Besoin | API | Statut |
|---|---|---|
| Lister les sorties, lire la sortie par défaut | `IMMDeviceEnumerator` (`EnumAudioEndpoints`, `GetDefaultAudioEndpoint(eRender, eConsole)`) | Documentée |
| Être prévenu d'un changement de sortie par défaut, d'un ajout ou d'un retrait de périphérique | `IMMNotificationClient` | Documentée |
| Lister les sessions audio **par processus** et par périphérique | `IAudioSessionManager2` + `IAudioSessionControl2::GetProcessId / GetState` | Documentée |
| **Changer la sortie d'une seule application** | `Windows.Media.Internal.AudioPolicyConfig` → `IAudioPolicyConfig::SetPersistedDefaultAudioEndpoint / GetPersistedDefaultAudioEndpoint` | **Non documentée** |

La dernière ligne correspond exactement à ce que fait *Paramètres › Son › Mélangeur de volume › Périphérique de sortie* pour une application. EarTrumpet et SoundVolumeView utilisent la même API. Microsoft ne fournit aucune API publique équivalente.

Deux identifiants d'interface (IID) existent :

- `ab3d4648-e242-459f-b02f-541c70306324` pour Windows 10 21H2 et plus, et Windows 11 ;
- `2a59116d-6c4f-45e0-a74f-707e3fef9258` pour Windows 10 1803 à 21H1.

L'identifiant du périphérique doit être passé sous la forme complète `\\?\SWD#MMDEVAPI#{id}#{e6327cad-dcec-4949-ae8a-991e976a79d2}`.

## 2. Limites

1. **API non documentée.** Une mise à jour de Windows peut la casser. L'appli le détecte, l'affiche (« API de routage INDISPONIBLE ») et ne modifie alors plus rien.
2. **Le processus doit déjà avoir ouvert l'audio.** Tant qu'il n'a aucune session audio, Windows répond `E_INVALIDARG` (0x80070057). L'appli attend donc la première session du jeu, puis réessaie toutes les 10 s en cas d'échec.
3. **Mode exclusif WASAPI** et **jeux réglés sur un périphérique précis** dans leurs options : le réglage Windows n'agit pas sur le flux en cours.
4. **Moteurs audio anciens** : certains ne rouvrent pas leur flux et demandent un redémarrage du jeu.
5. **Le réglage est mémorisé par chemin d'exécutable.** Si l'appli est fermée, un jeu relancé garde la dernière sortie appliquée. Le réglage d'origine de chaque jeu est mémorisé dans `state.json`. Il est rétabli à la désactivation, à l'exclusion du jeu ou à la désinstallation, à condition que le jeu soit ouvert à ce moment-là.
6. `ClearAllPersistedApplicationDefaultEndpoints` n'est **jamais** appelée, car elle efface les réglages de toutes les applications.

## 3. Règles de destination

```
*TC-HELICON* => Game (*TC-HELICON*)
```

- Une règle par ligne, sous la forme `motif de la sortie Windows => motif de la sortie des jeux`. Les motifs portent sur le nom affiché du périphérique, acceptent `*` et `?`, et ignorent la casse.
- La **première** règle qui correspond à la sortie Windows s'applique. La cible est la première sortie **active** dont le nom correspond.
- Si aucune règle ne correspond (G560, casque…), les jeux vont sur la sortie Windows elle-même.
- Si une règle correspond mais que sa cible est absente, les jeux vont sur la sortie Windows et un avertissement orange s'affiche.
- La règle cherche `TC-HELICON` plutôt que `GoXLR` parce que les noms varient : `System (TC-HELICON GoXLR)` sur le PC testé, `System (TC-Helicon GO XLR MINI)` d'après la documentation de la GoXLR Mini.
- Pour vérifier les noms réels sur un PC : l'onglet *Destination des jeux* liste les sorties actives, et le rapport de diagnostic montre ce que chaque règle reconnaît.

## Nouveautés de la 0.8

- **Page GoXLR en quatre sous-onglets** : *Console* (GoXLR dessinée, suivie et pilotée en direct), *Mixer* (volumes des mix A et B, sorties), *Samples* (banques, pads, ajout de sons convertis en WAV 48 kHz), *Réglages et routage*.
- **Page Cartes son** : toutes les cartes détectées, volume et muet des sorties Windows, vumètres des entrées (option). Voicemeeter par son API officielle, SteelSeries Sonar par l'interface locale de GG (non officielle). Option « GameAudioFollow prend le dessus » (`AudioTakeover`, activée par défaut) : masque la fenêtre du logiciel d'origine, rendue à la fermeture.
- **Contrôle manuel** (page *Sources audio*) : envoyer tout le son vers une sortie, revenir au mode précédent, basculer une source entre deux sorties.
- **Changement de sortie immédiat** : le pont des volumes est réveillé par Windows, anti-rebond du routage de 30 ms. Une application qui s'ouvre prend le volume de son potard dès le premier son.
- **Bouton FX toujours activé** (`GoXlrFxAlwaysOn`, désactivé par défaut) : rallumé à la connexion de la GoXLR et au changement de profil.
- **GoXLR Utility n'est plus lancé s'il démarre déjà avec Windows** (évitait l'erreur « already running »).
- Onglets déplaçables, couleur d'accent de Windows, présentation Windows 11.

Corrigé : ouvrir la page *Jeux et sessions* ajoutait les applications affichées à la liste d'exclusion, sans aucun clic.

## 3 bis-00. Potards GoXLR sur les enceintes (0.7)

**Le problème.** Les potards de la GoXLR règlent le volume *dans* la GoXLR. Une application envoyée sur les G560 en USB ne passe plus par la GoXLR, donc les potards n'ont plus d'effet sur elle.

**La solution, un pont en lecture seule.** L'application lit l'état de la GoXLR dans **GoXLR Utility** et reporte chaque potard sur le volume Windows des applications concernées :

- **Source des données.** Canal nommé `\\.\pipe\@goxlr.socket` (toujours présent sous Windows). Requête `"GetStatus"`, trame `[longueur sur 32 bits big-endian][JSON]`. Valeurs lues :
  - `Status.mixers.<numéro de série>.levels.volumes` : volume de chaque canal, de 0 à 255 ;
  - `fader_status.A..D` : `channel`, `mute_state` et `mute_type` de chaque potard.
- **Aucune commande envoyée par le pont.** Le pont n'envoie jamais rien d'autre que `GetStatus` : pas de simulation de potard, pas de conflit avec GoXLR Utility, qui reste seul maître de la GoXLR. Les seules commandes viennent de la page *GoXLR* et des touches Stream Deck `--goxlr-*`, sur une action de l'utilisateur (voir § 3 bis-000).
- **Fréquence.** Lecture environ 10 fois par seconde. Reconnexion automatique si GoXLR Utility redémarre. Si GoXLR Utility est absent, **aucun volume n'est touché**.
- **Sessions concernées.** Seules les sessions (application × périphérique) qui jouent **hors** des sorties GoXLR (`GoXlrOutputs`, par défaut `*TC-HELICON*`) sont réglées. Windows mémorise le volume par application **et** par périphérique : le côté GoXLR n'est donc jamais modifié, et la GoXLR garde la main sur le casque.
- **Pas de coup de volume au basculement.** Les sessions inactives côté enceintes sont tenues à jour en permanence. Au moment de basculer, le volume est déjà le bon.
- **Volume.** `volume Windows = (potard / 255) ^ courbe`, avec une courbe de 2 par défaut, réglable de 1 à 4. Le lissage limite chaque pas à 10 % (environ 0,5 s de 25 % à 100 %).
- **Sourdine.** Une application est coupée si son potard est sur « muet partout » (`MutedToAll`) ou « muet vers casque / Line Out / tout » (`MutedToX` avec `ToPhones`, `ToLineOut` ou `All`). « Muet vers le stream » ne coupe pas le son local.
- **Correspondance source → potard.** Colonne « Potard GoXLR » de l'onglet *Sources audio* :
  - Jeux et Elgato 4K → Game ;
  - Music → Music ;
  - Discord → Chat ;
  - Navigateur et applications sans source → System.

  L'écoute de l'Elgato (`svchost`) est reconnue grâce à l'identifiant de son entrée.
- **Volumes d'origine.** Ils sont mémorisés dans `volumes.json`, puis rendus quand le pont est désactivé, quand une source passe sur « Aucun », ou à la désinstallation.
- **Limites.**
  - Le ressenti du volume est proche de celui de la GoXLR, mais pas identique (courbe réglable).
  - L'égaliseur, le compresseur et les effets de la GoXLR ne s'appliquent pas aux enceintes.
  - Le format JSON de GoXLR Utility est lu de façon défensive. Le diagnostic enregistre sa réponse brute (`GameAudioFollow-goxlr-status.json`) pour corriger rapidement un écart.
- **Tests.** `test\VolumeTest.cs` simule GoXLR Utility (même canal, même trame, même structure JSON) et vérifie : courbe, lissage, sourdine, déconnexion et reconnexion, restauration, et session GoXLR jamais touchée.

## 3 bis-000. Page GoXLR : lancement, potards, profil, routage

La page **GoXLR** (barre latérale) regroupe ce qui concerne GoXLR Utility.

- **Lancement automatique** (`GoXlrAutoStart`, activé par défaut). Au démarrage, si `goxlr-daemon.exe` ne tourne pas, l'application le lance. Elle ne le lance **jamais** si l'application officielle (`GoXLR App.exe`) tourne. Chemin : `GoXlrUtilityPath` s'il est rempli, sinon les entrées « GoXLR Utility » des applications installées (`InstallLocation`, `DisplayIcon`), sinon `Program Files\GoXLR Utility` et `%LOCALAPPDATA%\Programs\GoXLR Utility`.
- **État affiché** : potards A à D (canal, volume, sourdine), profil actuel et liste des profils, matrice de routage. Il vient du même `GetStatus` que le pont, publié par `VolumeBridge.GoXlrStateChanged` (une lecture par seconde quand le pont est désactivé).
- **Commandes**, envoyées seulement au clic ou par le Stream Deck, sur une connexion à part (`GoXlrControl.Execute` : lecture de l'état, puis une requête) :

| Action | Requête GoXLR Utility |
|---|---|
| Charger un profil | `{"Command":["<série>",{"LoadProfile":["<nom>",true]}]}` |
| Activer / couper une route | `{"Command":["<série>",{"SetRouter":["Music","LineOut",true]}]}` |
| Couper / rétablir un potard | `{"Command":["<série>",{"SetFaderMuteState":["B","MutedToAll"]}]}` (ou `Unmuted`) |
| Volume d'un canal | `{"Command":["<série>",{"SetVolume":["Music",153]}]}` (0-255) |
| Ouvrir l'interface | `{"Daemon":"OpenUi"}` |

  Réponse : `"Ok"` ou `{"Error":"…"}`. Format tiré de `ipc/src/lib.rs` (`DaemonRequest`, `GoXLRCommand`) et de `goxlr-types` dans le dépôt de GoXLR Utility.
- **Stream Deck** : `--goxlr-route <entrée> <sortie> [toggle|on|off]`, `--goxlr-profile "<nom>"`, `--goxlr-mute <A-D|canal> [toggle|on|off]`, `--goxlr-volume <canal> <0-100>`. Noms d'entrées : `Microphone, Chat, Music, Game, Console, LineIn, System, Samples`. Sorties : `Headphones, BroadcastMix, ChatMic, Sampler, LineOut, StreamMix2` (casse et espaces ignorés, alias `casque`, `stream`). Ces commandes ne dépendent pas du moteur de routage : elles sont exécutées tout de suite.
- **Test** : `test\GoXlrTest.cs` vérifie la lecture (potards, profils, routes) et le JSON exact de chaque commande, sans matériel.

## 3 bis-0. La sortie Windows comme déclencheur global (0.6)

Chaque source en mode **Automatique** a ses propres règles, au format `sortie Windows => sortie de la source`. Si aucune règle ne correspond, la source va sur la sortie Windows elle-même. Un seul changement de sortie Windows synchronise donc toutes les sources :

| Source | Règle par défaut | Windows sur la GoXLR | Windows sur les G560 |
|---|---|---|---|
| Jeux | règles de destination : `*TC-HELICON* => Game (*TC-HELICON*)` | Game | G560 |
| Music | `*TC-HELICON* => Music (*TC-HELICON*)` | Music | G560 |
| Elgato 4K (écoute) | `*TC-HELICON* => Game (*TC-HELICON*)` | Game | G560 |
| Discord | `*TC-HELICON* => Chat (*TC-HELICON*)` | Chat | G560 |
| Système (son de Windows) | `*TC-HELICON* => System (*TC-HELICON*)` | System | G560 |
| Navigateur, autres applis | Non géré | inchangé | inchangé |

Fonctionnement :

- **Micro jamais modifié.** L'application n'écrit que des **sorties** (`EDataFlow.Render`). Le micro de Discord, son entrée par application et les entrées par défaut de Windows ne sont jamais modifiés. Le banc de test `test\ModeTest.cs` le vérifie.
- **Anti-rebond et routage minimal.** Les changements de périphérique sont regroupés pendant 30 ms (Windows envoie un événement par rôle). Une application déjà sur la bonne sortie n'est pas touchée. L'écoute de l'Elgato n'est relancée que si sa sortie change.
- **Journal.** Chaque changement de mode y est écrit, par exemple « Mode : Windows = System (GoXLR) ⇒ Jeux → Game, Music → Music… ». Le même résumé s'affiche en haut de l'onglet *Sources audio*.
- **Interrupteur « Suivi automatique ».** Il coupe toutes les sources en Automatique. Les sources en Manuel restent appliquées.

Migration : une configuration 0.4 ou 0.5 reçoit ces règles et le mode Automatique pour Music, Elgato 4K et Discord. Les sources déjà en Manuel le restent (elles sont prioritaires).

## 3 bis. Sources audio (sortie choisie à la main)

L'onglet **Sources audio** affiche une ligne par source :

- les sources prédéfinies : *Jeux*, *Elgato 4K*, *Music*, *Discord* et *Navigateur* ;
- toute autre application qui joue du son, même si elle n'appartient à aucune source.

Pour chaque ligne :

| Mode | Effet |
|---|---|
| **Automatique** | Suit la sortie Windows selon les règles de la source (voir le tableau du déclencheur global ci-dessus). |
| **Non géré** | Jamais modifiée. L'application rétablit seulement ce qu'elle avait elle-même changé. |
| **Manuel** | Toutes les applications de la source vont sur la sortie choisie dans la liste. Ce choix est **prioritaire** sur les règles automatiques et sur l'interrupteur de suivi. |

Commandes Stream Deck correspondantes : `--set <source> auto`, `--set <source> off` (Non géré) et `--set <source> "<sortie>"` (Manuel).

Fonctionnement :

- **Choisir une sortie** dans la liste passe la source en Manuel. Choisir la première ligne, « Automatique (…) », la remet en automatique.
- **Application sans source** : la régler crée automatiquement une source pour elle seule. Ce type de source passe avant les groupes.
- **Clic droit** : ajouter une application à une source existante, modifier les applications d'une source, ou supprimer une source créée pour une seule application.
- **Sortie choisie indisponible** (périphérique débranché, par exemple) : l'application ne change rien et ne choisit rien à ta place. Elle affiche un avertissement et réapplique ton choix dès que la sortie revient.
- **Retour en Automatique** : une application qui n'est pas un jeu retrouve le réglage qu'elle avait avant toute intervention de GameAudioFollow.
- **Enregistrement** : les choix sont sauvegardés dans `config.json` (`Sources`), réappliqués au démarrage et appliqués immédiatement, sans redémarrage.
- **Identification de la sortie** : par son identifiant Windows, avec le nom affiché en secours (l'identifiant change si le pilote est réinstallé).

Ordre de priorité pour chaque application :

1. source en Manuel ;
2. jeu en Automatique avec le suivi activé (règles de destination) ;
3. sinon, aucune modification.

> **GoXLR et casque.** Si le casque est branché **sur la GoXLR**, Windows ne voit pas de sortie « Casque » : il ne voit que les canaux System, Game, Chat, Music et Sample. Pour envoyer la musique au casque, choisis `Music (TC-HELICON GoXLR)` pour la source Music. Ensuite, dans l'application GoXLR, règle la matrice de routage pour que le canal Music aille au casque (Headphones) et pas aux enceintes. Un casque branché directement sur le PC apparaît, lui, comme une sortie Windows normale.

## 3 ter. Elgato 4K S et « Écouter ce périphérique » (svchost.exe)

Quand le son d'une carte d'acquisition est joué par **Son › Enregistrement › Propriétés › Écouter › « Écouter ce périphérique »**, c'est le service audio de Windows qui le lit. Il apparaît alors sous `svchost.exe`, et le routage par application ne peut pas agir dessus. GoXLR passe donc par une autre voie :

- **Identification de la session.** Elle porte l'identifiant de l'entrée (`…\svchost.exe%b{GUID de l'entrée}`). L'application la rattache à cette entrée, et donc à la bonne source, au lieu de l'afficher comme « svchost ».
- **Choix de la sortie.** L'application modifie le réglage **« Lire sur ce périphérique »** de l'entrée, comme dans le panneau Son, via `IPolicyConfig::SetPropertyValue` (non documentée) :
  - `{24dbb0fc-9311-4b3d-9cf0-18ff155639d4},0` : sortie (vide = sortie par défaut) ;
  - `{24dbb0fc-9311-4b3d-9cf0-18ff155639d4},1` : écoute activée.

  L'écoute est ensuite coupée puis réactivée pour appliquer le changement (environ 0,3 s de silence).
- **Comportement vérifié** sous Windows 11 avec une Elgato HD60 X : l'écriture fonctionne sans droits administrateur, et la session suit bien la nouvelle sortie.
- **Rattachement à une source.** La source *Elgato 4K* reconnaît les entrées `*4K S*`, `Elgato 4K*`, `*Game Capture*` et `*4K Capture*`. On peut modifier cette liste par clic droit › *Modifier la source*.
- **Les micros et casques-micros ne sont jamais modifiés**, même si leur nom correspond à un motif.
- **Retour en Automatique** : le réglage « Lire sur ce périphérique » d'origine est rétabli (mémorisé dans `state.json`).
- **Activer l'écoute.** Si « Écouter ce périphérique » est désactivé, l'application ne l'active pas d'elle-même. Clic droit sur la source › *Activer « Écouter ce périphérique »*.

## 3 ter bis. Source « Système » (son de Windows)

La source **Système** fait passer le son de Windows par le canal **System** de la GoXLR, comme les autres sources :

- **Applications reconnues** : `explorer.exe`, `ShellExperienceHost.exe`, `ShellHost.exe`, `StartMenuExperienceHost.exe`, `SystemSettings.exe`, `SearchHost.exe`, `SearchApp.exe` (liste modifiable par clic droit › *Modifier la source*). Elles sont routées par application, comme Discord ou Spotify, dès qu'elles ont ouvert leur propre session audio.
- **Modes, potard et Stream Deck** : Automatique / Non géré / Manuel, potard **System** sur les enceintes, `--set Système auto`, etc.
- **Session « Sons système »** (bips, alertes, sons de notification). C'est une session **partagée** par plusieurs processus (`IAudioSessionControl2::IsSystemSoundsSession`). `GetProcessId` ne désigne aucun processus, donc l'API de routage par application ne peut pas la déplacer. L'application la **surveille** : la ligne « Sons système Windows » indique la sortie utilisée et passe en orange si ce n'est pas celle que la source demande. Sans réglage manuel, cette session suit la **sortie Windows par défaut**. Avec Windows sur `System (TC-HELICON GoXLR)` ou sur les G560, elle est donc déjà au bon endroit. Pour la fixer à la main : *Paramètres › Son › Mélangeur de volume › Sons système* (bouton *Mélangeur de volume Windows* de l'onglet *Sources audio*).
- **Potard System sur les enceintes** : le pont des volumes règle aussi la session « Sons système » quand elle joue hors de la GoXLR (clé `system-sounds` dans `volumes.json`).
- **Migration** : une configuration existante reçoit la source Système, juste avant *Navigateur*.

## 3 quater. Stream Deck

Commandes à mettre sur une touche (action **Système › Ouvrir**, champ *Application/Fichier*) :

| Commande | Effet |
|---|---|
| `GameAudioFollow.exe --toggle Music` | Alterne la source Music entre ses deux sorties de bascule. Par défaut : `Music (TC-HELICON GoXLR)` ⇄ `*G560*`. |
| `GameAudioFollow.exe --set Music "*G560*"` | Met la source en Manuel sur cette sortie (nom exact ou motif). |
| `GameAudioFollow.exe --set Music auto` | Remet la source en Automatique. |

- **Fonctionne pour n'importe quelle source** (Discord, Elgato 4K…).
- **Copier une commande.** Le bouton « Copier la commande pour le Stream Deck » de l'onglet *Sources audio* donne la commande complète avec le bon chemin. Le clic droit sur une source propose aussi « Copier une commande pour le Stream Deck ».
- **Transmission.** Si l'application tourne déjà, le processus lancé par la touche lui transmet la commande par un canal local réservé à l'utilisateur Windows (*named pipe*), puis se ferme sans fenêtre. Sinon, l'application démarre réduite et applique la commande. Une notification confirme chaque bascule.
- **Ce que la bascule Music déplace.** Au moment de quitter la sortie 1, les applications sans source qui jouaient sur `Music (TC-HELICON GoXLR)` rejoignent la source Music. Tout ce qui passait par le canal Music suit donc la bascule, puis revient avec elle.

**Pourquoi la bascule passe par Windows et pas par le routeur de la GoXLR.** Les G560 sont branchées en USB : ce sont une sortie Windows (`Haut-parleurs (G560…)`), pas une sortie de la GoXLR. Le routeur de la GoXLR ne peut donc pas y envoyer le canal Music. Si un jour les enceintes sont branchées sur la **Line Out** de la GoXLR, la bascule se fera dans la GoXLR elle-même : le plugin Stream Deck officiel de GoXLR Utility sait déjà basculer une route (« Set / Toggle a Route », par exemple Music → Line Out), sans GameAudioFollow.

## 3 quinquies. Interface et thèmes

- Présentation inspirée de GoXLR Utility : en-tête (suivi automatique, *Réappliquer*, thème), barre latérale de navigation, trois cartes d'état (sortie Windows, destination des jeux, API de routage), puis la page choisie.
- **Thème clair / sombre** : bouton en haut à droite. Le choix est enregistré dans `config.json` (`UiTheme` : `clair` ou `sombre`). Au premier lancement, l'application reprend le thème des applications Windows.
- En mode sombre, la barre de titre (Windows 10 2004+ et Windows 11) et les barres de défilement (thème `DarkMode_Explorer`) passent aussi en sombre. Sur les versions qui ne le gèrent pas, elles restent claires, sans erreur.
- Code : `src/UI/Theme.cs` (palettes, rôles visuels, application récursive, menus), `src/UI/ThemedControls.cs` (interrupteur `ToggleSwitch`, bouton de navigation `NavButton`).

## 4. Comment un processus est reconnu comme un jeu

Un nom en `.exe` ne suffit jamais. Les règles s'appliquent dans cet ordre :

1. chemin exclu à la main ;
2. chemin ajouté à la main ;
3. motifs de la liste d'exclusion ;
4. motifs de la liste autorisée ;
5. exécutable situé dans une bibliothèque Steam (`libraryfolders.vdf`), Epic (manifestes `*.item`), GOG (registre) ou dans un dossier personnalisé (`C:\XboxGames` par défaut).

## 5. Architecture

```
Thread UI (WinForms) : interrupteur, listes, règles, journal, icône de notification
        ▲ EngineSnapshot                 │ UpdateConfig / ForceApply
RoutingEngine (thread MTA dédié + file de travail)
   IMMNotificationClient ─► réconciliation (30 ms)    minuteur 2 s ─► réconciliation
   Reconcile() :
     destination = règles(sortie Windows active)
     pour chaque processus : source = première source qui le reconnaît (sinon "Jeux" pour un jeu)
       source en Manuel                  → sortie choisie (si elle est active)
       jeu + Automatique + suivi actif   → destination des règles
       sinon, si modifié par nous        → rétablir l'original
       (toujours via Get/SetPersistedDefaultAudioEndpoint, une fois la session audio ouverte)
```

**Compromis :**

- **Sondage toutes les 2 s plutôt que des notifications de session.** C'est plus simple et robuste, pour environ 1 ms de CPU par passe.
- **.NET Framework 4.8 et le `csc.exe` fourni avec Windows**, sans aucun SDK à installer. En contrepartie, le code est en C# 5.
- **Écriture d'un identifiant de périphérique explicite** plutôt que « Par défaut ». C'est ce qui force le déplacement du flux en cours, mais le réglage reste mémorisé (voir la limite 5).
- **Seuls les rôles Console et Multimédia sont écrits**, comme dans les Paramètres de Windows. Le rôle Communications n'est pas touché.

## 6. Compiler

```bat
build.bat
```

Le script :

- génère le logo s'il manque (`tools\make-icon.ps1`, qui produit `res\app.ico`) ;
- compile `bin\GameAudioFollow.exe` ;
- compile `bin\GameAudioFollow-Setup.exe`, l'installateur qui embarque l'application.

Pour préparer ce qu'on envoie au testeur :

```powershell
powershell -ExecutionPolicy Bypass -File package.ps1
```

Le résultat est `dist\GameAudioFollow-Setup-<version>.exe`, plus un zip qui contient l'installateur et le LISEZ-MOI.

**Antivirus.** Bitdefender Advanced Threat Defense a classé comme malware un petit outil fraîchement compilé (faux positif). Il a ensuite bloqué et annulé les fichiers écrits par le compilateur. Avant de compiler, mets ce dossier en exception. Pour distribuer l'appli, il faut signaler le faux positif à l'éditeur de l'antivirus ou signer l'exe.

## 7. Installateur

L'installateur ne demande pas de droits administrateur. Il agit uniquement pour l'utilisateur courant :

- il installe l'appli dans `%LOCALAPPDATA%\Programs\GameAudioFollow` ;
- il crée un raccourci dans le menu Démarrer, et sur le Bureau si l'option est cochée ;
- il ajoute le lancement avec Windows en option (clé `HKCU\…\Run`, avec `--minimized`) ;
- il enregistre l'appli dans *Applications installées* (clé `HKCU\…\Uninstall\GameAudioFollow`).

Pour mettre à jour, il suffit de relancer un nouveau Setup : il ferme l'appli, remplace l'exe et conserve les réglages.

Il existe aussi un mode sans fenêtre pour les déploiements et les tests :

- `GameAudioFollow-Setup.exe /silent` installe avec le raccourci Bureau et le lancement avec Windows, mais n'ouvre pas l'appli ;
- `Desinstaller.exe /uninstall /silent` désinstalle sans poser de question et conserve les réglages.

La désinstallation (`Desinstaller.exe /uninstall`) se déroule ainsi :

1. elle ferme l'appli ;
2. elle lance `GameAudioFollow.exe --restore`, qui rétablit les réglages d'origine des jeux ouverts ;
3. elle supprime les raccourcis, le lancement avec Windows, l'entrée d'*Applications installées* et les fichiers ;
4. elle demande si les réglages (`%APPDATA%\GameAudioFollow`) doivent aussi être effacés.

## 8. Arborescence

```
build.bat / package.ps1
tools/make-icon.ps1            logo (System.Drawing, sans exe intermédiaire)
res/app.ico                    logo généré
setup/Setup.cs                 installateur / désinstalleur
src/Program.cs                 point d'entrée : instance unique, --diag, --restore, --minimized
src/Diagnostics.cs             rapport en lecture seule
src/Interop/*                  Core Audio (documenté), AudioPolicyConfig (non documenté), Win32
src/Audio/AudioDevices.cs      périphériques, sortie par défaut, sessions
src/Games/GameDetector.cs      Steam / Epic / GOG / listes / motifs
src/Core/Config.cs             configuration, état, stockage JSON, journal
src/Core/DestinationRules.cs   règles "sortie Windows => sortie des jeux"
src/Core/Sources.cs            sources audio (applications, entrées écoutées, bascule ; Automatique / Manuel)
src/Core/Commands.cs           commandes Stream Deck (--toggle, --set) et canal vers l'instance lancée
src/Core/VolumeBridge.cs       potards GoXLR -> volume Windows des applis hors GoXLR (lissage, restauration)
src/GoXlr/GoXlrClient.cs       lecture de l'état de la GoXLR dans GoXLR Utility (canal nommé)
src/GoXlr/GoXlrControl.cs      commandes GoXLR Utility (profil, route, sourdine, volume) et lancement du démon
src/UI/MainForm.GoXlr.cs       page GoXLR
src/Interop/PolicyConfig.cs    IPolicyConfig (non documentée) : "Écouter ce périphérique" d'une entrée
test/                          bancs de test (faux processus audio, capture de l'interface)
src/Core/RoutingEngine.cs      moteur de réconciliation
src/UI/MainForm.cs             interface + zone de notification
src/UI/Theme.cs                thème clair / sombre (palettes, rôles, barre de titre, menus)
src/UI/ThemedControls.cs       interrupteur et bouton de navigation dessinés aux couleurs du thème
```
