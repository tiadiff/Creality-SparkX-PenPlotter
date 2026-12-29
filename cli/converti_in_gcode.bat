@echo off
setlocal disabledelayedexpansion

echo ======================================================
echo    SPARKX i7 - PEN PLOTTER G-CODE GENERATOR
echo ======================================================
echo.

set "ERRORE="
set "SVG=%~f1"
for %%F in ("%~f1") do set "CARTELLA=%%~dpF"
if "%~1"=="" (
    echo Nessun file SVG specificato: uso il disegno di calibrazione.
    for %%F in ("%~dp0..\samples\calibrazione.svg") do set "SVG=%%~fF"
    set "CARTELLA=%~dp0output\"
)
for %%F in ("%SVG%") do set "NOME=%%~nF"
echo Elaborazione file: "%SVG%"

rem I file vengono creati accanto al disegno, quelli di prova nella cartella output
if not exist "%CARTELLA%" mkdir "%CARTELLA%"
pushd "%CARTELLA%" || set "ERRORE=1"

if not defined ERRORE (
    echo.
    echo Genero versione Dry-Run, il test di sicurezza in aria...
    python "%~dp0pen_plotter.py" "%SVG%" --dry-run || set "ERRORE=1"
)
if not defined ERRORE (
    echo.
    echo Genero versione Reale, il disegno su carta...
    python "%~dp0pen_plotter.py" "%SVG%" || set "ERRORE=1"
)

echo.
echo ======================================================
if defined ERRORE (
    echo ERRORE: conversione non riuscita, leggi il messaggio qui sopra.
) else (
    echo Operazione completata! Creati in "%CARTELLA%":
    echo  - "%NOME%_dryrun.gcode"  Test in aria, 5 mm sopra il foglio
    echo  - "%NOME%_draw.gcode"    Disegno reale
    echo  - "%NOME%_preview.html"  Anteprima visuale
    echo.
    echo IMPORTANTE: prima di avviare OGNI file abbassa la penna finche' la punta
    echo tocca il foglio. Il file prende quella posizione come altezza di contatto,
    echo e dopo ogni lavoro, test in aria compreso, la penna resta alta.
    start "" "%NOME%_preview.html"
)
echo ======================================================
pause

popd
if defined ERRORE exit /b 1
exit /b 0
