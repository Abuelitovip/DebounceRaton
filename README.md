# DebounceRaton

<img src="icono.png" width="96" alt="Icono de DebounceRaton">

> **English:** small Windows tray app that fixes **ghost double-clicks** and **drops while holding a button** caused by worn mouse switches. It has two settings that apply to every button: a *double-click block* time and a *release hold* time. The interface is in English and Spanish (picked from your Windows language, switchable in the window). Download `DebounceRaton.exe` from [Releases](../../releases), or download the ZIP and run `compilar.bat` to build it yourself with the compiler included in Windows (no SmartScreen warning on the resulting `.exe`).

Pequeña app para Windows que evita los **dobles clics fantasma** y los **cortes al mantener pulsado** que provocan los pulsadores de ratón gastados (rebote del switch).

Un solo `.exe` de ~25 KB, sin instalación ni dependencias: usa el .NET Framework 4 que ya viene con Windows 10/11.

## Qué hace

Tiene dos tiempos configurables, cada uno con un solo valor para todos los botones. Los botones (izquierdo, derecho, central y los dos laterales) se activan o desactivan por separado:

| Ajuste | Qué hace |
|---|---|
| **Anti doble clic** (todos los botones) | Ignora una pulsación que llega antes de X ms desde que soltaste ese botón. Elimina los dobles clics fantasma. |
| **Retener soltar** (todos los botones) | Cada "soltar" espera X ms antes de enviarse. Si en ese tiempo llega un "pulsar", era un rebote: se descartan los dos y el botón sigue pulsado. Protege arrastres y pulsaciones largas. `0` = desactivado. |

Por defecto: anti doble clic a **300 ms** y retener soltar a **50 ms**, con los botones izquierdo, derecho y central activados.

Ejemplo: mantienes el clic 9 segundos y a los 3 s el ratón suelta y vuelve a pulsar solo 80 ms después. Con "Retener soltar" a 100 ms o más, el programa en primer plano ve una única pulsación de 9 s.

**A tener en cuenta:** cada "soltar" llega con el retraso de "Retener soltar", y un doble clic real tiene que separar sus clics más que los dos tiempos. Ambos valores deben ser algo mayores que el rebote más largo de tu ratón.

## Cómo ajustarlo

La ventana tiene un **registro en vivo** de cada clic con los ms transcurridos desde que soltaste:

- `ok (xx ms desde soltar)`: pulsación aceptada. Haz dobles clics normales para ver tus tiempos reales.
- `BLOQUEADO (xx ms desde soltar)`: el anti doble clic la ha descartado.
- `REBOTE AL MANTENER, unido (xx ms)`: la retención ha juntado un soltar+pulsar falso.

Si ves `BLOQUEADO` mientras mantenías el botón, ese rebote se coló a través de la retención: sube "Retener soltar" por encima de esos ms.

Más cosas:
- Se queda en la **bandeja del sistema** (icono verde = activo, gris = pausado). Clic derecho para pausar o salir.
- Opción **Iniciar con Windows**.
- La configuración se guarda en `%APPDATA%\DebounceRaton\config.ini`.
- Ignora los clics simulados por otros programas (macros, automatizaciones).
- Interfaz en **español e inglés** (ver abajo).

## Idiomas

Los textos están en la carpeta [`idiomas`](idiomas), un archivo por idioma (`es.txt`, `en.txt`). `compilar.bat` los mete todos dentro del `.exe`. Al abrirse usa el idioma de Windows (si no está, inglés) y en la ventana hay un desplegable **Idioma** para cambiarlo; la elección se guarda.

**Añadir un idioma:** copia `idiomas/en.txt` con el código de 2 letras del idioma (por ejemplo `fr.txt`), traduce lo que va después de cada `=` (deja igual las claves y los `{0}`, `{1}`) y ejecuta `compilar.bat`. Si falta algún texto, se muestra en inglés.

Para probar una traducción sin recompilar, pon una carpeta `idiomas` junto al `.exe`: sus archivos tienen prioridad sobre los de dentro.

## Descargar

Dos opciones:

1. **Compilarlo tú (sin avisos de SmartScreen).** Pulsa **Code → Download ZIP**, descomprímelo y haz doble clic en `compilar.bat`. Genera `DebounceRaton.exe` en la misma carpeta en un par de segundos, sin instalar nada. Como el `.exe` lo crea tu propio PC, Windows no lo trata como descargado y no avisa al abrirlo.
   - Si Windows avisa al abrir `compilar.bat` (porque el ZIP vino de Internet), pulsa **Más información → Ejecutar de todas formas**. Para evitarlo, antes de descomprimir haz clic derecho en el ZIP → **Propiedades** → **Desbloquear**.
2. **Exe ya hecho.** Baja `DebounceRaton.exe` de [Releases](../../releases). Al ser un ejecutable sin firmar, SmartScreen mostrará un aviso la primera vez: **Más información → Ejecutar de todas formas**.

## Compilar a mano

`compilar.bat` hace esto (en PowerShell, dentro de la carpeta), con un `/resource` por cada archivo de `idiomas`:

```powershell
C:\Windows\Microsoft.NET\Framework64\v4.0.30319\csc.exe /target:winexe /optimize+ /out:DebounceRaton.exe /win32icon:icono.ico /resource:idiomas\es.txt,lang.es.txt /resource:idiomas\en.txt,lang.en.txt DebounceRaton.cs
```

El icono se dibuja en el propio código (clase `IconArt`). Si lo cambias, regenera `icono.ico` con `DebounceRaton.exe /exportar-icono icono.ico` y vuelve a compilar.

## Cómo funciona por dentro

Instala un hook de ratón de bajo nivel (`WH_MOUSE_LL`) que descarta las pulsaciones y sueltas que considera rebote. Cuando retiene un "soltar" y no llega ningún rebote, lo reenvía con `SendInput` usando un temporizador de alta resolución (~1 ms).

`pruebas/Prueba.cs` simula secuencias de clics (sin que lleguen a ninguna ventana) contra una compilación con `/define:TEST_MODE` y muestra lo que deja pasar el filtro.

## Licencia

[MIT](LICENSE)
