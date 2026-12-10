# Premiers pas avec Fylr

[Toutes les langues](README.md) · [Fylr 0.3.79](https://github.com/4ls4mi/Fylr/releases/tag/v0.3.79) · [Fylr sur GitHub](https://github.com/4ls4mi/Fylr)

## Installer et mettre à jour

Téléchargez et exécutez `Fylr-0.3.79-x64-setup.exe` sous Windows x64. Si le PC n’a pas le .NET 10 Desktop Runtime, le programme d’installation l’installe lui-même ; acceptez la demande de Windows. Lancez Fylr depuis le menu Démarrer ou cliquez sur **Open Fylr** à la fin de l’installation. Dans Fylr, ouvrez **Main menu → Updates → Check for updates**. Vous pouvez y télécharger et installer les mises à jour, ou activer la mise à jour automatique.

## Parcourir et personnaliser

- **This PC** s’ouvre par défaut. Cliquez sur **Devices and drives** pour replier ou déplier la liste des lecteurs. **Home** regroupe **Quick access**, **Favourites & shared** et l’activité récente. Pour démarrer sur Home, repérez **Open Fylr to** dans **Settings → Navigation → Tabs and workspaces**.
- Le menu du volet latéral propose **Full**, **Icons only** et **Hidden**. En mode Full, faites glisser le séparateur pour ajuster la largeur. Si le volet est masqué, cliquez sur **Show navigation panel** à côté du bouton Précédent. Dépliez **Windows** en bas du volet pour accéder aux outils système.
- Cliquez sur un segment du fil d’Ariane pour vous rendre à cet emplacement. Son chevron affiche les dossiers et archives qu’il contient directement. Cliquez dans la partie vide de la barre d’adresse pour retrouver les chemins récents, ou utilisez **Ctrl+L** pour modifier le chemin. Le menu **View** propose plusieurs tailles d’icônes, ainsi que **List**, **Details**, **Tiles** et **Content**.
- Utilisez **Ctrl+T** pour ouvrir un onglet, **Ctrl+K** pour rechercher, **Alt+↑** pour remonter d’un dossier et **Ctrl+A** pour tout sélectionner. Avec **Ctrl+clic**, ajoutez ou retirez un élément. Avec **Maj+clic**, sélectionnez une plage. Faites glisser la souris depuis une zone vide pour tracer un rectangle de sélection.

Pour retrouver l’apparence d’origine, choisissez **Fylr default** dans **Settings → Appearance → Whole-app design**.

## Masquer ou protéger des éléments

- Faites un clic droit sur un élément et choisissez **Hide**. **View → Show → Hidden items** affiche les éléments masqués ordinaires en atténué. Choisissez **Unhide** dans le menu contextuel pour retirer l’attribut Masqué. Le contenu reste lisible.
- Choisissez **Lock with password…** pour chiffrer un fichier ou un dossier à son emplacement actuel. Lorsque vous l’ouvrez dans Fylr, le mot de passe est demandé et l’élément est restauré. Verrouillez-le de nouveau après utilisation. **Protect copy with password…** crée un fichier chiffré `.fylrlock` à part et laisse l’original lisible.
- Sur un exécutable ou un raccourci compatible, **Require password to launch in Fylr…** demande un mot de passe avant que Fylr lance l’application. Un lancement direct depuis Windows permet de passer outre cette demande.

## Propriétés, Corbeille et Panneau de configuration

Sélectionnez un élément et appuyez sur **Alt+Entrée**, ou choisissez **Properties** dans son menu contextuel. Les onglets **Details**, **Security**, **Sharing** et **Shortcut** s’affichent selon le type d’élément. Dans **Recycle Bin**, utilisez **View** pour changer la présentation ou choisir **Item icons**. Tracez un rectangle de sélection, utilisez Ctrl ou Maj, ou appuyez sur **Ctrl+A**. **Delete permanently…** et **Empty Recycle Bin** demandent confirmation. Ouvrez **Control Panel** dans le groupe **Windows** du volet latéral. Les outils pris en charge s’affichent avec le thème de Fylr. Les autres peuvent s’ouvrir dans Windows.

## Intégration à Windows et sélecteur de fichiers

Dans **Settings → Integrations → Windows replacement**, activez **Use Fylr for Windows replacements**. Cette option redirige les accès compatibles aux dossiers et lecteurs, **Win+E** et le Gestionnaire des tâches vers Fylr. Windows peut demander une autorisation d’administration. Désactivez l’option pour rétablir ces accès. Si la configuration est incomplète, réactivez l’option pour réessayer ou choisissez **Turn off and restore Windows**. **Open Fylr in Windows Default apps** sert à associer les archives ZIP et les bibliothèques Windows.

Laissez Fylr en cours d’exécution pour les boîtes de dialogue compatibles d’ouverture, d’enregistrement et de sélection de dossier. Relancez les applications qui avaient chargé leur sélecteur avant l’activation. Vous pouvez continuer à utiliser Fylr pendant que le sélecteur est ouvert. Il a son propre volet redimensionnable et ses propres réglages d’affichage. **Search this PC** recherche sur les lecteurs indexés. **Use Windows picker** confie la demande au sélecteur de Windows. Les boîtes de dialogue personnalisées ou anciennes peuvent conserver leur interface.

## Gestionnaire des tâches et limites par application

Ouvrez **Task Manager** dans le volet latéral ou appuyez sur **Ctrl+Maj+Échap** lorsque l’intégration est active. Dans **Processes**, faites glisser les séparateurs pour redimensionner les colonnes. **Download** et **Upload** indiquent les débits, tandis que **TCP** indique le nombre de connexions. La mesure démarre automatiquement lorsqu’elle est disponible. Si les débits restent indisponibles après une demande d’autorisation de Windows, réessayez avec **Enable network rates**. Ouvrez **App limits** pour consulter ou retirer des limites. Un clic droit sur un processus permet d’appliquer les limites disponibles pour le processeur, la mémoire ou le réseau.
