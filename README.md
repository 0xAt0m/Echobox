# Echobox (v0.14)

Echobox est une soundboard pour Windows 11 pensée pour Discord : ta voix et les sons sont mélangés dans un micro virtuel, et tu entends les sons dans ton casque.

## Comment ça marche

```
Ton vrai micro ─► nettoyage de la voix ─► effet de voix ─┐
   (passe-haut, réduction de bruit,      (facultatif)      ├─► mélange ─► limiteur ─► « CABLE Input » ═══► « CABLE Output » ─► Discord
    porte facultative)                         │           │
                                               │  Sons d'Echobox ─► (baissés quand tu parles, facultatif)
                                               ▼              │
                          ton casque ◄─ ta voix (avec un effet) + les sons
```

L'application capture ton micro, y ajoute les sons, et envoie le tout dans VB-Cable. Discord écoute le bout « CABLE Output » du câble comme s'il s'agissait d'un micro. Ta voix et les sons passent ensemble, à tout moment.

## Pile technique choisie

| Choix | Pourquoi |
|---|---|
| **C# / .NET 8 + WPF** | Natif Windows, léger, exe unique, accès direct aux API Win32 (raccourcis globaux). |
| **NAudio 2.2.1** (WASAPI) | Bibliothèque audio .NET de référence : capture micro, sortie vers *deux* périphériques différents en même temps, mélange en temps réel, MP3/WAV/M4A/FLAC. |
| **VB-Cable** (gratuit) | Écrire un vrai pilote de micro virtuel demande un pilote noyau signé. VB-Cable fait exactement ça et est standard chez les streamers. |
| **RNNoise** (Xiph, BSD) | Réduction de bruit par réseau de neurones, très légère. Suivie d'un expandeur guidé par sa détection de parole, qui fait taire le souffle résiduel entre les phrases (30 ms de latence au total). Appliquée à la voix seule, avant le mélange : les sons ne sont jamais filtrés, contrairement à la suppression de bruit de Discord. Sources dans `native/rnnoise`, compilées en `rnnoise.dll` par la release. |
| **Hook clavier bas niveau** (Win32 `WH_KEYBOARD_LL`) | Raccourcis qui marchent même quand l'appli est réduite ou qu'un jeu est au premier plan, et qui distinguent AltGr de Ctrl+Alt. |

## Installation

**Le plus simple** : télécharge **`Echobox-Setup.exe`** depuis la dernière [release](../../releases/latest) et lance-le (v0.9). L'installeur, sans droits administrateur pour Echobox elle-même :

- installe Echobox dans `%LOCALAPPDATA%\Programs\Echobox` (menu Démarrer, raccourci Bureau en option) et la ferme d'abord si elle tourne ;
- installe le **runtime .NET 8 Desktop** et **VB-Cable** s'ils manquent (Windows demande l'autorisation administrateur pour chacun, et l'accord pour le pilote VB-Audio) ;
- si VB-Cable vient d'être installé, propose sur la dernière page de **redémarrer maintenant ou plus tard** ;
- se désinstalle depuis Paramètres Windows → Applications (tes sons et réglages sont gardés).

La mise à jour automatique continue de fonctionner (elle utilise le zip de la release).

**Sans installeur** : télécharge `Echobox-win-x64.zip`, décompresse-le dans un dossier, puis double-clic sur **`install.bat`**. Il fait tout :

1. installe le **runtime .NET 8 Desktop** s'il manque : installeur officiel de Microsoft lancé en administrateur (réponds Oui à la demande de Windows), sinon, si tu refuses, dans ton profil utilisateur. Le script vérifie ensuite que .NET 8 fonctionne vraiment ;
2. installe **VB-Cable** s'il manque (téléchargé depuis vb-audio.com), même si .NET a échoué. Windows demande deux confirmations : l'autorisation administrateur, puis l'installation du pilote audio VB-Audio ;
3. ferme Echobox si elle tourne (et l'ancienne Soundboard), installe dans `%LOCALAPPDATA%\Programs\Echobox` et crée les raccourcis « Echobox » sur le Bureau et dans le menu Démarrer ;
4. si VB-Cable vient d'être installé, propose de **redémarrer maintenant** (M) ou **plus tard** (P). Après le redémarrage, vérifie dans Paramètres Windows → Son que la sortie est ton casque et l'entrée ton vrai micro (l'installation de VB-Cable met parfois « CABLE Input » par défaut).

Depuis le code source, le même `install.bat` (à la racine du dépôt) installe le **SDK .NET 8** s'il manque, compile, puis fait les mêmes étapes.

Si une installation automatique échoue, le script donne le lien pour la faire à la main : [VB-Cable](https://vb-audio.com/Cable/) (extraire, lancer `VBCABLE_Setup_x64.exe` en administrateur, redémarrer) et [.NET 8](https://dotnet.microsoft.com/download/dotnet/8.0).

**Démarrage automatique** : Echobox se lance avec Windows, réduite dans la zone de notification (icône près de l'horloge). Ta voix et les sons passent dans Discord sans ouvrir la fenêtre. Fermer la fenêtre la garde active ; pour quitter vraiment : clic droit sur l'icône → « Quitter ». Tout se règle dans **Paramètres → Démarrage et arrière-plan**.

Pourquoi pas un « service Windows » ? Un service tourne hors de ta session : il ne peut ni capter ton micro ni recevoir tes raccourcis clavier. Une appli lancée à l'ouverture de session, discrète dans la zone de notification, est la bonne solution (c'est ce que font Discord ou Voicemeeter).

**Surveillance** : si ton casque sans fil s'éteint puis se rallume, si un périphérique est débranché/rebranché ou après une mise en veille, l'audio est relancé tout seul (nouvel essai toutes les 5 à 60 s tant que le périphérique manque). La pastille en bas à gauche indique l'état : vert = actif, orange = à vérifier, rouge = Discord ne reçoit rien.

**Désinstaller** : `uninstall.bat` (garde tes sons et réglages).

**Mise à jour** : décompresse la nouvelle version n'importe où et relance son `install.bat`. Il remplace la version installée au même endroit ; tes sons, icônes, raccourcis et réglages (`%APPDATA%\Echobox`) sont conservés. Tu peux ensuite supprimer le dossier décompressé.

## Réglages

**Dans Echobox** (choisis automatiquement au premier lancement, à vérifier) :
- *Mon vrai micro* : ton micro (casque, micro USB…). **Pas** « CABLE Output ».
- *Micro virtuel (vers Discord)* : **CABLE Input (VB-Audio Virtual Cable)**.
- *Retour des sons (casque)* : ton casque.

**Dans Discord** → Paramètres → Voix et vidéo :
- *Périphérique d'entrée* : **CABLE Output (VB-Audio Virtual Cable)**.
- *Suppression du bruit* : **désactivée**. Krisp prend les sons pour du bruit et les coupe, ou coupe ta voix pendant un son. Echobox nettoie ta voix à sa place (Paramètres → Voix et mixage).
- *Annulation de l'écho* : **désactivée**.
- *Contrôle automatique du gain* : **désactivé** (il fait monter et descendre le volume pendant les sons).
- *Sensibilité d'entrée* : en automatique, ou réglée assez bas pour que les sons passent même quand tu ne parles pas. Avec « Appuyer pour parler », les sons ne passent que touche enfoncée.

**Dans Windows** : ne mets pas « CABLE Output » comme sortie par défaut et n'active pas « Écouter ce périphérique » dessus (sinon double son).

## Mixeur (v0.14)

Page « Mixeur » : un volume par destination, pour que monter ta voix pour Discord ne fasse plus saturer tes clips.

- **Entrée micro** : gain de ton micro, commun à tout (laisse-le vers 100 %). Un avertissement s'affiche si ton micro sature déjà avant Echobox (niveau d'entrée Windows trop haut) : ça, aucun réglage ne peut le réparer après coup.
- **Discord** (CABLE Input) : « Ma voix » et « Sons », puis le limiteur −1 dB existant (Paramètres → Voix et mixage).
- **Clipo** : « Ma voix » (piste Micro, tube `Echobox.Voice`) et « Sons » (piste Soundboard, tube `SoundboardW11.Clipo`), chacun avec son propre limiteur −1 dB, toujours actif. Le protocole des tubes ne change pas.
- **Casque** : « Ma voix » (même réglage que « M'entendre dans le casque ») et « Sons ».

Mise à jour depuis une version plus ancienne : l'ancien volume « Ma voix » devient l'envoi Discord (tes amis t'entendent pareil), l'entrée micro repart à 100 % et Clipo reçoit ta voix à 100 %. Les volumes de chaque piste dans Clipo (écoute, montage) ne changent pas l'enregistrement : ils s'ajoutent à ces réglages.

## Effets de voix (v0.10)

Page **Effets de voix** dans la barre latérale. Un effet à la fois, appliqué à ta voix avant le mélange : les sons ne sont jamais modifiés.

| Effet | Ce qu'il fait | Réglage « Intensité » |
|---|---|---|
| Grave | voix plus basse | −2 à −12 demi-tons (défaut −6) |
| Aiguë | voix plus haute, façon dessin animé | +2 à +12 demi-tons (défaut +7) |
| Monstre | très grave, aigus coupés, légère saturation | −5 à −12 demi-tons |
| Robot | modulation en anneau à 50 Hz + résonance métallique | dosage avec ta voix |
| Radio | talkie-walkie : bande 500–2600 Hz, saturation, grésillement seulement quand tu parles | saturation |
| Téléphone | bande 300–3400 Hz, 8 kHz, quantification façon vieux réseau | dégradation |
| Écho | répétitions toutes les 280 ms | nombre et volume des répétitions |
| Cathédrale | réverbération de grande salle (Freeverb) | taille et volume de la salle |
| Distorsion | voix saturée | gain |
| Autotune (v0.13) | ta voix est recalée **en permanence**, même quand tu parles, sur les notes de la tonalité choisie : chaque grain de voix est reposé exactement à la période de la note visée (PSOLA, formants gardés) | vitesse de correction : les 20 % du haut = instantanée, note plate, effet « robot » maximal (défaut) |
| Vocodeur (v0.13) | synthé à 20 bandes qui chante, une octave au-dessus de ta voix, la note de la gamme la plus proche, avec tes mots | chœur (quinte et octave au-dessus) |
| Harmonie (v0.12) | ta voix + tierce et quinte au-dessus : chœur à trois voix | volume des deux voix ajoutées |
| Foule (chorus) | plusieurs voix en même temps : trois copies légèrement décalées et désaccordées | profondeur |

- **Clic** sur un effet : il s'active ; re-clic : retour à ta voix normale. Le changement se fait par fondu de 30 ms (pas de clic audible).
- **Clic droit** : raccourci clavier global. Le raccourci fonctionne en bascule (activer / couper), y compris en jeu. « Voix normale » peut aussi avoir son raccourci pour tout couper. Un bip dans ton casque confirme (montant = activé, descendant = coupé) ; tes amis ne l'entendent pas.
- **Intensité** : réglée en direct pour l'effet sélectionné, mémorisée par effet.
- **M'entendre dans le casque** : ta voix avec son effet est renvoyée dans ton casque *seulement quand un effet est actif* (défaut), *toujours* ou *jamais*, avec son propre volume. Elle arrive avec un léger retard (≈ 0,1 s) : capture, réduction de bruit et passage par le câble virtuel.
- Echobox démarre toujours avec ta voix normale (l'effet actif n'est pas gardé). L'effet en cours s'affiche dans la barre latérale (clic dessus pour le couper) et dans l'infobulle de l'icône de notification.
- Latence ajoutée vers Discord : aucune pour les filtres, ≈ 20 ms pour les changements de hauteur.
- Clipo (piste « Micro ») reçoit ta voix avec son effet, comme Discord.
- **Tonalité et gamme** (autotune et vocodeur) : tonique de Do à Si, gamme majeure (défaut), mineure, pentatonique ou chromatique. Avec « chromatique », l'autotune recale sur n'importe quel demi-ton : c'est le réglage le plus discret.
- Latence de l'autotune et de l'harmonie : ≈ 35 ms (analyse de la hauteur + deux périodes et demie de voix).
- v0.13 : la détection de hauteur est réglée pour la voix parlée (seuil tolérant, garde contre les erreurs d'octave, maintien de 80 ms dans les trous) ; en v0.12 elle ne reconnaissait qu'un tiers de la voix parlée, d'où un autotune presque inaudible.

## Exporter, partager et importer (v0.11)

**Réglages → Sauvegarde → Exporter…** ouvre une fenêtre où tu choisis quoi mettre dans le fichier `.zip` :

- **Sons** : coche ceux que tu veux (boutons « Tous » / « Aucun »), avec leurs icônes, volumes et rognages, et en option leurs raccourcis clavier ;
- **Audio et voix** : micro, casque et VB-Cable (par leur nom), volumes, réduction de bruit, porte, baisse des sons, limiteur, intensité des effets de voix, normalisation ;
- **Raccourcis « Tout arrêter » et effets de voix** ;
- **Apparence et démarrage** : thème, couleur, disposition, lancement avec Windows, mises à jour.

Deux boutons préremplissent les cas courants :

- **« Tout, pour changer de PC »** : tous les sons et tous les réglages (`Echobox-sauvegarde-AAAA-MM-JJ.zip`) ;
- **« Des sons, pour les partager »** : les sons cochés, sans raccourcis ni réglages (`Echobox-sons-AAAA-MM-JJ.zip`). Rien de personnel (périphériques, réglages) n'est mis dans le fichier.

Pour partager un seul son : clic droit sur sa tuile → **Partager (exporter ce son)…**

**Importer** : **Réglages → Sauvegarde → Importer…**, ou glisse le `.zip` sur la fenêtre d'Echobox. La fenêtre d'import montre ce que contient le fichier (pack de sons ou sauvegarde) et te laisse choisir les sons à prendre (cochés), s'il faut garder leurs raccourcis, les **ajouter** à tes sons ou les **remplacer**, et quels réglages reprendre.

- Un import de sons seuls s'applique tout de suite. Si tu reprends des réglages, Echobox redémarre toute seule.
- Les périphériques sont retrouvés **par leur nom** ; ceux absents du PC gardent le choix actuel.
- Un son déjà présent (importé deux fois) n'est pas dupliqué. Un raccourci déjà utilisé sur ce PC n'est pas repris (à redéfinir), et tes sons gardent les leurs.
- Avant chaque import, une copie de secours complète est enregistrée dans `%APPDATA%\Echobox\sauvegardes`. Pour revenir en arrière, importe-la en mode « remplacer ».
- Les fichiers exportés par la v0.8 à la v0.10 s'importent toujours (ils contiennent tout).

## Utilisation

- **Importer** : bouton « + Importer des sons » ou glisser-déposer des fichiers (WAV, MP3, M4A, AAC, WMA, FLAC, AIFF). Les sons sont copiés dans `%APPDATA%\Echobox\sounds`.
- **Jouer** : clic sur la tuile, ou raccourci clavier.
- **Clic droit sur une tuile** : modifier le son, définir le raccourci, changer l'icône (PNG, JPG…), renommer, supprimer.
- **Modifier le son** : volume propre au son (0 à 400 %, bouton « Normaliser »), début et fin (rognage), avec forme d'onde et aperçu dans le casque seulement. Le début et la fin se règlent directement sur la forme d'onde (clic gauche : début, clic droit : fin, glisser un repère pour le déplacer, molette pour zoomer et caler le repère sur l'onde, Maj + molette pour défiler), en tapant la valeur en secondes (ex. `1,25` ; ↑ / ↓ dans le champ : ±0,1 s), ou au clavier : **Maj + ← / →** décale le début, **Ctrl + ← / →** décale la fin, de 0,1 s (0,01 s avec **Alt** en plus). **Espace** lance l'aperçu. La fenêtre affiche le volume perçu (LUFS) et le pic (dBFS) de la partie gardée, avant et après ton réglage. Le fichier d'origine n'est pas modifié : tu peux tout réinitialiser. Une tuile modifiée affiche « ✂ » et son volume.
- **Volume perçu (LUFS)** : chaque tuile affiche le volume perçu du son tel qu'il est joué (en liste et en grandes tuiles ; au survol en tuiles compactes). « Normaliser » vise ce volume perçu (norme EBU R128 / ITU-R BS.1770), et non plus le pic comme avant la v0.7 : deux sons normalisés paraissent aussi forts l'un que l'autre. Le pic reste sous −1 dBFS ; un son très dynamique qui saturerait reste donc un peu sous la cible. **Paramètres → Volume des sons** : niveau visé (−18 LUFS conseillé) et « Normaliser tous les sons ».
- **Paramètres → Voix et mixage** : réduction de bruit de ta voix (activée, intensité « Normale » ; « Légère » = RNNoise seul comme en v0.7.2, « Forte » = deux passes de RNNoise et silence complet entre les phrases), porte de bruit qui coupe ton micro sous un seuil (désactivée), baisse des sons quand tu parles (désactivée, −10 dB), limiteur à −1 dBFS sur le micro virtuel (activé). Tout se règle en direct.
- **Vu-mètres** : sous « Mon vrai micro », le niveau de ta voix captée ; sous « Micro virtuel », ce qui part vers Discord.
- **Tout arrêter** : bouton, et clic droit dessus pour lui donner un raccourci global.
- **Paramètres → Apparence** : 5 thèmes (Sombre, Clair, Minuit, Néon, Forêt), couleur d'accent, affichage des sons en grandes tuiles, tuiles compactes ou liste.
- **Recherche** : champ « Rechercher un son » en haut de la page Sons. Le son en cours de lecture est entouré et marqué d'une icône.
- **Volumes** : « Ma voix vers Discord », « Sons vers Discord », « Sons dans le casque » en bas de la page Sons (jusqu'à 200 %) ; tous les autres (entrée micro, Clipo) dans la page « Mixeur ».

Conseil raccourcis : préfère Ctrl+Alt+chiffre, les touches du pavé numérique ou F13–F24 (via un clavier ou une souris programmable). Une combinaison déjà prise par une autre appli s'affiche en rouge. Un raccourci est « consommé » par Echobox : il n'arrive plus à l'appli au premier plan. **AltGr ne déclenche jamais de raccourci** (depuis la v0.7.1) : AltGr+3 écrit toujours « # », même si Ctrl+Alt+3 est attribué à un son. Pour déclencher Ctrl+Alt+3, utilise Ctrl et la touche Alt de gauche.

## Mises à jour automatiques

À chaque démarrage, Echobox regarde la dernière release publiée sur ce dépôt GitHub. Si elle est plus récente :
- par défaut, elle télécharge l'archive `Echobox-win-x64.zip`, vérifie son empreinte SHA-256 (`.sha256` publié à côté), remplace ses fichiers et redémarre toute seule en 2 à 3 secondes ;
- si « Installer automatiquement les mises à jour au démarrage » est désactivé (Paramètres → Mises à jour), un bandeau propose « Installer et redémarrer ».

Le bouton « Vérifier maintenant » fait la même vérification à la demande. Tes sons et réglages (`%APPDATA%\Echobox`) ne sont jamais touchés. Le dépôt doit rester **public** : la vérification utilise l'API GitHub sans jeton. Sans réseau, rien ne se passe et l'appli réessaie au prochain démarrage.

### Publier une nouvelle version

1. Mettre à jour `<Version>` dans `src/Echobox.csproj` (ex. `0.6.1`) et pousser sur `main`.
2. Le workflow `.github/workflows/release.yml` voit qu'il n'existe pas encore de release `v0.6.1` : il compile sur Windows, crée le tag et publie la release avec l'archive et son empreinte. Les copies installées la récupèrent à leur prochain démarrage.

Un push sans changement de version ne publie rien. Le workflow peut aussi être relancé à la main (onglet Actions → Release → Run workflow).

## Renommage en Echobox (v0.6)

L'application s'appelait « Soundboard ». Au premier lancement de la v0.6, les sons, icônes, raccourcis et réglages de `%APPDATA%\SoundboardW11` sont repris automatiquement dans `%APPDATA%\Echobox`, et l'ancienne entrée de démarrage automatique est supprimée. Depuis la v0.6.1, Echobox désinstalle elle-même les versions antérieures à chaque démarrage, quelle que soit la façon dont elle a été installée (zip de la release, `install.bat` ou mise à jour automatique) : elle arrête l'ancienne Soundboard ou une copie plus ancienne d'Echobox, supprime `%LOCALAPPDATA%\Programs\SoundboardW11`, les raccourcis « Soundboard » et l'ancien démarrage automatique, et crée le raccourci « Echobox » du menu Démarrer (et du Bureau s'il y en avait un). Les données ne sont jamais supprimées. Dans Clipo, remplace `Soundboard.exe` par `Echobox.exe` dans Réglages → Son → Application de la piste Soundboard.

## Clipo (pistes « Soundboard » et « Micro » des clips)

Depuis la v0.7.3, Echobox publie aussi **ta voix seule, après réduction de bruit** (passe-haut, RNNoise, expandeur, porte, gain d'entrée, puis volume « Ma voix » de la colonne Clipo du mixeur et limiteur −1 dB), sans les sons, dans le tube `\\.\pipe\Echobox.Voice` : même protocole v1 (mono, 48 kHz, flottant 32 bits). Clipo 1.4.4 ou plus l'utilise pour sa piste « Micro » quand Echobox est ouverte, au lieu d'enregistrer ton vrai micro avec son souffle ; Echobox fermée, Clipo reprend le périphérique choisi. Le tube « sons seuls » ci-dessous ne change pas.

Depuis la v0.5, Echobox publie pour [Clipo](https://github.com/0xAt0m/Clipo) (0.5 ou plus) une copie des **sons seuls, sans ta voix**. Clipo s'y connecte tout seul ; rien à régler. L'état est visible dans **Paramètres → Clipo**.

- **Tube nommé** : `\\.\pipe\SoundboardW11.Clipo`, serveur côté Echobox, écriture seule, utilisateur courant uniquement, un seul client, reconnexion automatique. Il démarre avec l'application, même réduite dans la zone de notification, et survit aux relances du moteur audio.
- **Point de branchement** : `ClipoTapSampleProvider` enveloppe `_soundsMicVolume` dans `AudioEngine.Start`, c'est-à-dire les sons tels que Discord les reçoit, **avant** l'ajout de la voix. Les aperçus de l'éditeur de son (casque seulement) n'y figurent pas, et le volume du casque n'a pas d'effet sur la piste.
- **Protocole v1** (petit-boutiste) : en-tête de 16 octets envoyé à chaque connexion : `SBCL` · version `1` (u16) · canaux `2` (u16) · fréquence du mélangeur (u32, ex. 48000) · format `1` = flottant 32 bits (u16) · réservé `0` (u16). Puis les échantillons entrelacés G, D, G, D… en continu, silence compris. Si la fréquence change (autre périphérique), la connexion est fermée et Clipo relit un nouvel en-tête. Sans micro virtuel actif, aucune connexion n'est acceptée.
- **Règle d'or : ne jamais bloquer le fil audio.** Le relais copie chaque bloc dans une file bornée (64 blocs) et rend la main ; si Clipo lit trop lentement, les blocs les plus anciens sont jetés et Clipo les remplace par du silence. Rien n'est copié quand Clipo n'est pas connecté.
- **À ne pas changer sans mettre Clipo à jour** : le nom `Echobox.exe`, le nom du tube, le protocole (toute évolution = version 2, à coordonner avec `core/src/soundboard.rs` de Clipo), le mode partagé (jamais exclusif), une seule sortie audio par processus.
- Pas de retard ajouté côté Echobox : Clipo compense déjà 40 ms (réglable dans Clipo).

## Dépannage

**Je n'entends plus aucun son du PC (sauf Discord).** L'installation de VB-Cable a mis « CABLE Input » comme sortie par défaut de Windows. Tout le son du PC part alors dans le câble, donc vers le micro Discord, et plus rien n'arrive au casque. Correction : Paramètres Windows → Système → Son → **Sortie** : choisis ton casque. Vérifie aussi **Entrée** : ton vrai micro, pas « CABLE Output ». Depuis la v0.1.2, Echobox affiche une alerte et un bouton « Ouvrir les paramètres son » dans ce cas.

**Mes amis ne m'entendent plus quand Discord est sur « CABLE Output ».** C'est normal si Echobox est fermée : c'est elle qui fait passer ta voix dans le câble. Laisse-la ouverte (réduite si tu veux). Si elle est ouverte, regarde les vu-mètres en parlant :
- la barre sous « Mon vrai micro » ne bouge pas : mauvais micro choisi dans la liste, ou Windows bloque l'accès (Paramètres → Confidentialité et sécurité → Microphone → « Autoriser les applications de bureau à accéder au microphone » doit être activé) ;
- elle bouge, mais pas celle sous « Micro virtuel » : vérifie que « Micro virtuel » est sur « CABLE Input » et que « Ma voix » n'est pas à 0 % ;
- les deux bougent : le problème est côté Discord (entrée sur « CABLE Output », sensibilité d'entrée, ou redémarre Discord après l'installation de VB-Cable). Paramètres Windows → Son → Entrée → « CABLE Output » doit aussi montrer un niveau quand tu parles.

**« Micro virtuel indisponible : 0x8889000A ».** Une autre application tient « CABLE Input » en mode exclusif. Ouvre le Panneau de configuration Son (Win+R, tape `mmsys.cpl`) :
- onglet **Lecture** → « CABLE Input » → Propriétés → **Avancé** → décoche « Autoriser les applications à prendre le contrôle exclusif de ce périphérique » ;
- onglet **Enregistrement** → « CABLE Output » → même réglage.
Puis ferme les applis audio qui pourraient l'utiliser et relance Echobox. Echobox réessaie aussi d'elle-même quand tu reviens sur sa fenêtre.

**Discord n'entend pas les sons.** Vérifie l'entrée Discord (« CABLE Output ») et désactive la suppression du bruit.

**Ma voix disparaît pendant qu'un son joue, ou certains sons sont coupés.** C'est la suppression de bruit de Discord (Krisp) : elle prend les sons pour du bruit. Désactive-la dans Discord, ainsi que l'annulation de l'écho et le contrôle automatique du gain, et laisse Echobox nettoyer ta voix (Paramètres → Voix et mixage → Réduction de bruit). Pour qu'on t'entende mieux par-dessus un son, active « Baisser les sons quand je parle ».

**Il y a un souffle ou un bruit blanc sur mon micro.** Active « Réduction de bruit de ma voix » avec l'intensité « Normale » ou « Forte » : RNNoise seul (« Légère ») laisse un léger souffle quand tu te tais, surtout dans les premières secondes. Seule ta voix est traitée : un son faible de la soundboard n'est jamais coupé ni baissé. **Dans les clips Clipo**, la piste « Micro » reçoit ta voix nettoyée par Echobox depuis Clipo 1.4.4 ; avant, Clipo enregistrait directement ton vrai micro, avec son souffle. S'il reste un bruit quand tu te tais, active aussi « Couper mon micro quand je ne parle pas » et monte le seuil jusqu'à ce que la barre « Mon vrai micro » retombe à zéro quand tu ne parles pas.

**« La mise à jour a échoué : Access to the path '…\AppData\Local\Temp\…\Echobox.exe.old' is denied ».** Echobox a été lancée en double-cliquant sur `Echobox.exe` *à l'intérieur* du zip, sans l'extraire : Windows la fait alors tourner depuis un dossier temporaire où la mise à jour ne peut pas écrire (et qu'il peut vider). Correction : clic droit sur le zip → « Extraire tout… » vers `%LOCALAPPDATA%\Programs\Echobox`, quitte Echobox (zone de notification → Quitter) et lance `Echobox.exe` depuis ce dossier ; le raccourci du menu Démarrer et le démarrage automatique sont repointés tout seuls. Depuis la v0.7.2, Echobox lancée depuis le zip s'installe d'elle-même dans ce dossier et s'y relance, et une mise à jour depuis le zip s'installe aussi là.

**Un raccourci Ctrl+Alt se déclenche quand je tape #, @ ou € avec AltGr.** Windows envoie AltGr comme « Ctrl gauche + Alt droit » : avant la v0.7.1, AltGr+3 lançait donc le son de Ctrl+Alt+3 et le « # » ne s'écrivait pas. Corrigé en v0.7.1 : Echobox repère AltGr et laisse passer le caractère.

**Des sons normalisés n'ont pas le même volume.** Avant la v0.7, « Normaliser » se fiait au pic du son. Clique sur « Normaliser tous les sons » (Paramètres → Volume des sons) : ils seront réglés sur leur volume perçu.

## Hypothèses de ce prototype (à valider)

1. **Relancer un son en cours le redémarre** au lieu de le superposer à lui-même. Plusieurs sons *différents* peuvent jouer en même temps.
2. **Ta voix n'est pas renvoyée dans ton casque**, seulement les sons.
3. Le micro virtuel s'appuie sur **VB-Cable** plutôt qu'un pilote maison.
4. L'édition est non destructive : réglages enregistrés dans la config, fichier intact. Le volume du son s'ajoute aux volumes globaux.
5. Une seule instance à la fois : la relancer ré-affiche la fenêtre de celle qui tourne déjà.
6. La piste Clipo suit ce que Discord reçoit (sons après le volume « Sons vers Discord ») ; les aperçus casque n'y sont pas. La baisse des sons quand tu parles et le limiteur ne s'y appliquent pas : Clipo garde les sons entiers.
7. La baisse des sons et la porte se déclenchent sur ta voix nettoyée (détection de parole de RNNoise quand la réduction est active, sinon le niveau).

## Limites connues / prochaines étapes possibles

- Pas testé sur un vrai PC Windows : le code C# compile, mais la partie XAML et l'audio n'ont pas pu être exécutés depuis l'environnement de développement.
- Pas de réorganisation des tuiles par glisser-déposer.
- Les gros fichiers (plusieurs minutes) sont chargés entièrement en mémoire.
- Si un périphérique est débranché, il faut le re-sélectionner dans la liste.

## Structure

```
src/
  Echobox.csproj         projet .NET 8 WPF
  App.xaml(.cs)          couleurs et styles
  MainWindow.xaml(.cs)   interface, import, menus, raccourcis
  Dialogs.cs             saisie de raccourci, renommage, choix de l'import
  Backup.cs              export / import des sons et réglages (.zip)
  SoundEditWindow.cs     édition d'un son (volume, rognage, forme d'onde)
  ThemeManager.cs        thèmes, couleur d'accent, barre de titre Windows 11
  TrayIcon.cs            icône de la zone de notification
  AutoStart.cs           lancement à l'ouverture de session (clé Run de l'utilisateur)
  Audio/DeviceWatcher.cs détection des périphériques branchés / débranchés
  Updater.cs             mise à jour automatique depuis les releases GitHub
  Audio/ClipoStream.cs   tube nommé pour Clipo (protocole v1) et relais « sons seuls »
  HotkeyManager.cs       raccourcis globaux (hook clavier bas niveau, AltGr ignorée)
  LegacyCleanup.cs       désinstallation des versions antérieures
  Models.cs              configuration (%APPDATA%\Echobox\config.json)
  Audio/AudioEngine.cs   capture micro, mélange, deux sorties
  Audio/VoiceEffects.cs  effets de voix, retour de la voix dans le casque, bip de confirmation
  Audio/VoiceEffectsAdvanced.cs  détection de hauteur (YIN), PSOLA, autotune, vocodeur, harmonie, chorus
  MainWindow.VoiceEffects.cs  page « Effets de voix »
  Audio/CachedSound.cs   sons décodés en mémoire
  Audio/FormatAdapters.cs conversion mono/stéréo et fréquence
  Audio/Loudness.cs      volume perçu (LUFS, BS.1770) et pic, filtres biquad
  Audio/VoiceProcessing.cs réduction de bruit (RNNoise + expandeur), porte, baisse des sons, limiteur
install.bat              installation (.NET 8, VB-Cable, Echobox), dans le dépôt et dans le zip de release
installer/Echobox.iss    installeur Echobox-Setup.exe (Inno Setup), construit par le workflow de release
install-dotnet.ps1       détection, installation et vérification de .NET 8 (appelé par install.bat)
install-vbcable.ps1      détection et installation de VB-Cable (appelé par install.bat)
native/
  rnnoise/               sources RNNoise v0.1.1 (BSD, voir COPYING)
  build-rnnoise.sh       compile rnnoise.dll (MinGW) ; lancé par le workflow de release
```
