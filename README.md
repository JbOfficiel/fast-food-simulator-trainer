# Fast Food Trainer

Versions de validation du launcher Windows 11 x64. Le code publié ici concerne le launcher et son système de mise à jour. Les fonctions de jeu sont encore en développement.

Le premier lancement copie le launcher dans le dossier utilisateur LocalAppData et crée un raccourci dans le menu Démarrer. Les lancements suivants recherchent automatiquement la dernière release stable du dépôt au démarrage puis toutes les 30 minutes. Le launcher vérifie la taille et l’empreinte SHA-256 publiées par GitHub avant de remplacer son exécutable. Si la nouvelle version ne confirme pas son démarrage, il restaure la précédente.

## Compilation et publication

Compiler sur Windows avec le SDK .NET 10. Pour le canal public de validation, utiliser la même version dans la compilation et dans le tag GitHub.

```powershell
dotnet publish -c Release -p:Version=0.1.1 -p:ReleaseRepository=JbOfficiel/fast-food-simulator-trainer -p:VerifyRelease=true -o ..\github-v2
gh release create v0.1.1 ..\github-v2\FastFoodTrainer.exe --title "Validation du launcher 0.1.1"
```

Le canal attend une release stable contenant un fichier nommé `FastFoodTrainer.exe`. Le code vérifie que le téléchargement vient du dépôt sélectionné et de l’infrastructure de téléchargement GitHub.

## Essais sous Windows

Le script `test-update.py` lance les exécutables réellement compilés dans des dossiers temporaires Windows. Le mode GitHub télécharge la release publique. Le mode local sert les fichiers sur la boucle locale et teste le remplacement, le refus d’une mauvaise empreinte, la restauration après un démarrage invalide et l’absence de téléchargement pour une version identique.

```powershell
dotnet publish -c Release -p:Version=0.1.0 -p:TestReleaseEndpoint=http://127.0.0.1:18379/releases/latest -o ..\build-v1
dotnet publish -c Release -p:Version=0.1.1 -p:TestReleaseEndpoint=http://127.0.0.1:18379/releases/latest -o ..\build-v2
python test-update.py
python test-update.py --github
```

Le mode GitHub suppose que les deux binaires compilés existent dans les dossiers voisins `github-v1` et `github-v2`.
