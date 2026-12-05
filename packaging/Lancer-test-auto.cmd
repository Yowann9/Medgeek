@echo off
rem Lance Medgeek en mode test automatique (Windows demandera les droits administrateur).
rem Les resultats sont enregistres dans le dossier "autotest" a cote de Medgeek.exe.
cd /d "%~dp0"
start "" "%~dp0Medgeek.exe" --autotest
