# DictaMeeting 🎙 — Manual de Usuario

**[🇪🇸 Español](USER_GUIDE.md) | [🇬🇧 English](USER_GUIDE.en.md)**

Bienvenido al **Manual de Usuario de DictaMeeting**, la aplicación nativa para Windows (10 y 11) diseñada para grabar, transcribir en tiempo real, diarizar y resumir reuniones presenciales y videoconferencias de forma **100% local, privada y sin requerir tarjeta gráfica dedicada**.

---

## 📋 Índice

1. [Instalación y Primer Inicio](#1-instalación-y-primer-inicio)
   - [Instalador vs. Versión Portable](#instalador-vs-versión-portable)
   - [Asistente de Primer Arranque (First-Run Wizard)](#asistente-de-primer-arranque-first-run-wizard)
2. [Configuración de Fuentes de Audio](#2-configuración-de-fuentes-de-audio)
   - [Modos de Grabación](#modos-de-grabación)
   - [Configuración del Micrófono](#configuración-del-micrófono)
   - [Captura del Sistema (WASAPI Loopback) para Teams, Zoom o Meet](#captura-del-sistema-wasapi-loopback-para-teams-zoom-o-meet)
   - [Prueba y Calibración de Vúmetros](#prueba-y-calibración-de-vúmetros)
3. [Durante la Reunión (Flujo en Vivo)](#3-durante-la-reunión-flujo-en-vivo)
   - [Iniciar y Pausar la Grabación](#iniciar-y-pausar-la-grabación)
   - [Visualización de Transcripción y Auto-Scroll Inteligente](#visualización-de-transcripción-y-auto-scroll-inteligente)
   - [Identificación de Hablantes y Renombrado en Caliente](#identificación-de-hablantes-y-renombrado-en-caliente)
   - [Tarjetas de Resumen en Vivo](#tarjetas-de-resumen-en-vivo)
   - [Silenciamiento Rápido (Mute)](#silenciamiento-rápido-mute)
   - [Capturas de Pantalla de una Ventana](#capturas-de-pantalla-de-una-ventana)
4. [Finalización y Procesamiento Post-Reunión](#4-finalización-y-procesamiento-post-reunión)
   - [Detener la Reunión](#detener-la-reunión)
   - [Procesamiento Definitivo de Alta Calidad](#procesamiento-definitivo-de-alta-calidad)
   - [Reconciliación Automática de Participantes](#reconciliación-automática-de-participantes)
5. [Reproductor y Sincronización Audio-Texto](#5-reproductor-y-sincronización-audio-texto)
   - [Navegación Interactiva por la Transcripción](#navegación-interactiva-por-la-transcripción)
   - [Búsqueda Rápida en el Texto](#búsqueda-rápida-en-el-texto)
6. [Generación de Actas Ejecutivas con IA](#6-generación-de-actas-ejecutivas-con-ia)
   - [Configuración de Proveedor (OpenRouter o Servidor Propio)](#configuración-de-proveedor-openrouter-o-servidor-propio)
   - [Niveles de Detalle y Secciones Opcionales](#niveles-de-detalle-y-secciones-opcionales)
   - [Edición y Copia del Acta Generada](#edición-y-copia-del-acta-generada)
7. [Diccionario y Vocabulario Personalizado](#7-diccionario-y-vocabulario-personalizado)
   - [Añadir Términos Técnicos y Nombres Propios](#añadir-términos-técnicos-y-nombres-propios)
   - [Corrección Fonética Automática](#corrección-fonética-automática)
8. [Historial y Exportación de Reuniones](#8-historial-y-exportación-de-reuniones)
   - [Formatos Disponibles (Markdown, TXT, JSON, MP3)](#formatos-disponibles-markdown-txt-json-mp3)
   - [Estructura de la Carpeta de Reunión](#estructura-de-la-carpeta-de-reunión)
9. [Gestión y Almacenamiento de Modelos](#9-gestión-y-almacenamiento-de-modelos)
   - [Cambio de Directorio de Modelos](#cambio-de-directorio-de-modelos)
   - [Descarga y Eliminación Modular](#descarga-y-eliminación-modular)
10. [Idioma de la Interfaz](#10-idioma-de-la-interfaz)

---

## 1. Instalación y Primer Inicio

### Instalador vs. Versión Portable

DictaMeeting se distribuye en dos modalidades para Windows x64:

- **Instalador Oficial (`DictaMeeting-v2.1-Setup.exe`)**:
  - No requiere permisos de administrador (se instala en la cuenta del usuario actual).
  - Crea accesos directos en el menú Inicio y en el Escritorio.
  - Proporciona un desinstalador limpio desde *Configuración > Aplicaciones* de Windows.
- **Paquete Portable (`DictaMeeting-v2.1-win-x64-portable.zip`)**:
  - No requiere instalación.
  - Descomprime el archivo ZIP en cualquier carpeta o unidad externa y ejecuta `DictaMeeting.exe`.

### Asistente de Primer Arranque (First-Run Wizard)

La primera vez que abras DictaMeeting, se mostrará el asistente de bienvenida:

1. **Detección Automática de Hardware**: El sistema analiza los núcleos de tu CPU y la memoria RAM para sugerir los modelos ideales.
2. **Descarga en 1 Clic**: El botón **"Descargar modelos"** descarga los que falten:
   - **Parakeet TDT 0.6B v3** (~640 MB): modelo predeterminado para la transcripción en vivo.
   - **Qwen3-ASR 1.7B** (~2,2 GB): modelo predeterminado para la transcripción final.
   - **Modelo de resumen en vivo** (Qwen 2.5 1.5B, ~1 GB).
3. Puedes omitir el asistente si deseas configurar los modelos manualmente más tarde desde la pantalla de Configuración.

---

## 2. Configuración de Fuentes de Audio

### Modos de Grabación

En la barra lateral izquierda puedes seleccionar qué fuentes capturar:

| Modo | Cuándo utilizarlo | Fuentes activas |
|---|---|---|
| **Videoconferencia** (Recomendado) | Microsoft Teams, Zoom, Google Meet, Slack, Webex | Micrófono físico + Audio del sistema (bucle invertido) |
| **Solo Micrófono** | Reuniones presenciales en sala, notas de voz o dictados individuales | Únicamente tu micrófono seleccionado |
| **Solo Sistema** | Seminarios web (*webinars*), vídeos grabados o llamadas donde no hablas | Únicamente el audio reproducido en Windows |

### Configuración del Micrófono

1. Abre el desplegable **Micrófono** y selecciona tu dispositivo de entrada (micrófono integrado, auriculares USB o micrófono de sobremesa).
2. Habla al micrófono: el vúmetro verde/azul oscilará indicando la señal entrante.

### Captura del Sistema (WASAPI Loopback) para Teams, Zoom o Meet

DictaMeeting utiliza la tecnología **WASAPI Loopback** nativa de Windows:

- No necesitas instalar cables virtuales de audio (Virtual Audio Cable) ni software adicional.
- Selecciona en **Dispositivo de Salida / Sistema** los altavoces o auriculares por los que escuchas a tus compañeros en la llamada.
- Todo lo que oigas a través de Teams, Zoom o tu navegador será capturado fielmente sin eco.

> [!TIP]
> Si utilizas auriculares en la videollamada, asegúrate de que el dispositivo seleccionado en DictaMeeting coincide exactamente con el dispositivo de salida configurado en Teams/Zoom.

### Prueba y Calibración de Vúmetros

Antes de iniciar la reunión, puedes comprobar que los niveles de entrada se encuentran en un rango óptimo:
- **Nivel Verde**: Volumen ideal de habla.
- **Nivel Amarillo**: Volumen alto.
- **Nivel Rojo**: Posible saturación. DictaMeeting incluye un limitador suave (*soft-clipper* con curva `tanh`) para evitar distorsiones digitales.

---

## 3. Durante la Reunión (Flujo en Vivo)

### Iniciar y Pausar la Grabación

1. En la parte superior, escribe opcionalmente un **Título de la Reunión** (por defecto: `Reunión YYYY-MM-DD`).
2. Pulsa el botón principal **[ Iniciar Reunión ]** (o presiona la barra espaciadora si el foco está en el botón).
3. El indicador cambiará a rojo pulsante con el tiempo transcurrido (`00:00:00`).
4. Si necesitas hacer un descanso o tratar un asunto privado fuera de acta, pulsa **[ Pausar ]**. Pulsa **[ Reanudar ]** para continuar.

### Visualización de Transcripción y Auto-Scroll Inteligente

- Las frases transcritas aparecen en pantalla con una latencia inferior a 1–2 segundos.
- **Comportamiento SmartScroll**:
  - Mientras el usuario se encuentra al final de la transcripción, la vista desciende suavemente a medida que se añaden nuevas intervenciones.
  - Si haces scroll hacia arriba con la rueda del ratón para consultar algo dicho minutos antes, el auto-scroll se pausa automáticamente para no interrumpir tu lectura.
  - Para reanudar el auto-scroll automático, simplemente vuelve a desplazarte hasta el final.

### Identificación de Hablantes y Renombrado en Caliente

DictaMeeting detecta acústicamente los diferentes participantes y les asigna provisionalmente etiquetas (`SPEAKER_00`, `SPEAKER_01`, etc.):

1. En el panel derecho de **Participantes**, verás la lista de interlocutores detectados, su tiempo de habla acumulado y el número de intervenciones.
2. **Renombrado en caliente**: Haz clic sobre cualquier nombre (ej. `SPEAKER_00`), escribe el nombre real (ej. `Aritz Villodas`) y presiona Intro o haz clic fuera del campo.
3. **Actualización instantánea**: Automáticamente, todos los segmentos pasados y futuros de ese interlocutor reflejarán el nombre real en pantalla.

### Tarjetas de Resumen en Vivo

Si tienes activado el resumen local (con el modelo Qwen 2.5 1.5B descargado):
- Cada ~35 segundos, el motor embebido analiza la conversación reciente.
- Una tarjeta superior muestra una síntesis ejecutiva concisa (2–4 líneas) para ponerte al día de inmediato si te has distraído o has entrado tarde a la reunión.

### Silenciamiento Rápido (Mute)

Haz clic en el icono del micrófono en la barra superior para silenciar rápidamente tu entrada local sin interrumpir la grabación del audio de los demás participantes.

### Capturas de Pantalla de una Ventana

Función opcional y **desactivada por defecto** para conservar el contenido compartido (diapositivas, documentos) junto a la grabación.

1. Abre **Ajustes de grabación** (botón de controles deslizantes junto a *Iniciar*) y, en la tarjeta **Capturas de pantalla**, activa *Guardar capturas de una ventana durante la grabación*.
2. Elige la ventana en **Ventana a capturar** (lista de ventanas abiertas con su icono; pulsa **Actualizar** si acabas de abrir la reunión). Puedes cambiarla o pulsar **Quitar** en cualquier momento, también durante la grabación.
3. Ajusta, si quieres:
   - **Frecuencia**: cada 30 s, cada minuto (recomendado) o cada 2 minutos.
   - **Sensibilidad**: porcentaje de la zona comparada que debe cambiar para guardar una captura nueva (alta 2 %, media 4 %, baja 8 %).
   - **Zona comparada**: márgenes que se ignoran (por defecto 5 % izquierda, 20 % derecha, 12 % arriba y abajo), donde suelen aparecer las cámaras de los participantes, la barra de controles o el reloj. La vista esquemática muestra la zona resultante.

Cómo funciona:
- Solo se captura la ventana elegida —nunca el escritorio completo—, aunque esté tapada por otras. El cursor no aparece en las imágenes.
- La primera captura de cada grabación se guarda siempre; después, cada nueva imagen se compara con la **última guardada** y solo se guarda si el cambio supera la sensibilidad elegida. Así se obtiene, por ejemplo, una imagen por diapositiva.
- Bajo el título de la reunión verás el estado: ventana capturada y número de capturas guardadas. Si la ventana se **minimiza**, las capturas se pausan y se reanudan solas al restaurarla; si se **cierra**, se indica y la grabación de audio continúa con normalidad. Si quedan **menos de 500 MB libres** en el disco, las capturas se pausan (el indicador lo muestra en naranja) para dejar el espacio al audio, y se reanudan solas al liberar espacio.
- No se captura nada fuera del periodo de grabación. En Windows 10 el sistema puede mostrar un breve borde amarillo alrededor de la ventana en el momento de cada captura.

> Igual que con el audio, avisa a los participantes de que se guardan capturas de pantalla.

---

## 4. Finalización y Procesamiento Post-Reunión

### Detener la Reunión

Al concluir la sesión, pulsa el botón **[ Detener ]**. Aparecerá un cuadro de confirmación para evitar cierres accidentales.

### Procesamiento Definitivo de Alta Calidad

Al detener la grabación, DictaMeeting ejecuta el pipeline de **post-procesado definitivo**:
1. **Consolidación de audio**: Cierra y optimiza el archivo `audio.mp3`.
2. **Transcripción definitiva de alta fidelidad**: Ejecuta Whisper sobre el audio completo para maximizar la precisión ortográfica y semántica.
3. **Diarización acústica global**: Analiza los patrones de voz a lo largo de toda la grabación para resolver solapamientos y refinar la separación de hablantes.
4. **Reconciliación de nombres**: Transfiere los nombres que asignaste durante la reunión a los clusters definitivos mediante el algoritmo `SpeakerReconciler`.

Un banner superior animado te mostrará el progreso porcentual. Puedes seguir navegando por la transcripción provisional mientras se completa el procesado.

---

## 5. Reproductor y Sincronización Audio-Texto

Una vez finalizada la reunión, DictaMeeting activa el **Reproductor Interactivo**:

- **Reproducir / Pausa**: Pulsa el botón de reproducción o presiona la barra espaciadora.
- **Salto directo al audio**: Haz clic sobre cualquier frase o palabra en la transcripción; el reproductor saltará instantáneamente al segundo exacto en el que fue pronunciada.
- **Resaltado en tiempo real**: Durante la reproducción, la frase que se está escuchando se resalta visualmente en la pantalla.
- **Barra de desplazamiento temporal**: Arrastra el cursor de la barra de progreso para avanzar o retroceder libremente.

---

## 6. Generación de Actas Ejecutivas con IA

DictaMeeting puede transformar la transcripción completa en un **acta ejecutiva profesional**:

### Configuración de Proveedor (OpenRouter o Servidor Propio)

Ve a **Ajustes › Actas con IA** y elige el proveedor que quieres configurar:
- **Opción A: OpenRouter AI**:
  - Introduce tu API Key de OpenRouter (`sk-or-...`) y pulsa **Guardar clave**.
  - En **Modelos**, añade los modelos que quieras usar escribiendo el identificador que aparece en la página de cada modelo en openrouter.ai (por ejemplo `anthropic/claude-sonnet-5.5` u `openai/gpt-6.2-sol`) y pulsa **Añadir** o Intro.
  - Cada modelo de la lista se puede **Editar** o **Eliminar**.
  - La clave se cifra inmediatamente con **Windows DPAPI** (`ProtectedData.Protect`). Solo tu usuario de Windows puede leerla.
- **Opción B: Servidor Local / Personalizado (Compatible con OpenAI)**:
  - Endpoint: ej. `http://localhost:11434/v1` (Ollama), `http://localhost:1234/v1` (LM Studio), o tu pasarela corporativa LiteLLM / vLLM.
  - En **Modelos**, añade uno o varios modelos con el nombre que ofrece tu servidor (ej. `qwen3.8-27b`, `llama-4`). También se pueden editar y eliminar.
  - **Probar conexión** usa el modelo marcado en la lista (o el primero si no hay ninguno marcado).

### Niveles de Detalle y Secciones Opcionales

Al pulsar **[ Generar Acta ]** en una reunión completada, puedes personalizar:
- **Servidor**: OpenRouter o Servidor personalizado.
- **Modelo**: uno de los modelos que has añadido en Ajustes para ese servidor. La aplicación recuerda el último modelo elegido en cada servidor.
- **Idioma del Acta**: Español o English.
- **Nivel de Detalle**:
  - *Breve*: Puntos clave y decisiones en 1 página.
  - *Normal*: Resumen equilibrado con tabla de acciones.
  - *Detallada*: Registro completo de debates, argumentos y acuerdos.
  - *Exhaustiva*: Síntesis minuciosa de cada intervención relevante.
- **Secciones Opcionales**:
  - Lista de Asistentes y Participación.
  - Decisiones Firmes Acordadas.
  - Tabla de Compromisos y Tareas (Acción | Responsable | Plazo).
  - Cuestiones Pendientes y Próximos Pasos.

### Edición y Copia del Acta Generada

El acta se presenta en un visor con soporte de edición directa. Puedes:
- Editar el texto directamente para añadir notas o correcciones.
- Copiar todo el contenido al portapapeles con el botón **[ Copiar ]**.
- El acta se guarda automáticamente en tres formatos dentro de la carpeta de la reunión: `acta.md` (Markdown), `acta.docx` (Word) y `acta.pdf`. Word y PDF conservan el formato: títulos y subtítulos, negritas, cursivas, listas, citas, tablas, enlaces y separadores. Cada versión del acta tiene también sus tres archivos en la subcarpeta `actas/`, y al editarla se actualizan los tres.
- El botón **[ Guardar ]** guarda una copia donde elijas, en Word, PDF o Markdown.
- Para leer el acta con más espacio, pulsa el botón de las flechas (⟷) en la cabecera del panel lateral: se amplía hasta dejar la transcripción en su ancho mínimo. Púlsalo otra vez para volver al ancho anterior. También puedes arrastrar el separador hasta ese mismo límite.

---

## 7. Diccionario y Vocabulario Personalizado

Para evitar que los modelos de voz confundan términos técnicos, nombres propios de la empresa o acrónimos:

1. Dirígete a **Configuración > Vocabulario**.
2. Escribe los términos que sueles utilizar en tus reuniones, separados por comas o líneas (ej. `Kubernetes, OAuth2, CRM, Tecnalia, WebSockets`).
3. Pulsa **[ Guardar Vocabulario ]**.
4. El motor fonético (`PhoneticRuleEngine`) ajustará las probabilidades y corregirá automáticamente las transcripciones en vivo.

---

## 8. Historial y Exportación de Reuniones

En la pestaña **Historial**:
- Consulta todas tus sesiones grabadas ordenadas cronológicamente.
- **Búsqueda en tiempo real**: Busca por título, fecha o palabras habladas dentro del contenido de las reuniones.

### Formatos Disponibles y Botones de Exportación

Con un solo clic puedes abrir o exportar:
- **[ 📁 Abrir Carpeta ]**: Abre el explorador de archivos de Windows en la carpeta de la sesión.
- **[ 📄 Markdown (.md) ]**: Transcripción formateada con metadatos, participantes y marcas de tiempo, ideal para Obsidian, Notion o GitHub.
- **[ 📝 Texto (.txt) ]**: Archivo de texto plano legible.
- **[ ⚙ JSON (.json) ]**: Archivo estructurado con metadatos, participantes, duración y matriz completa de segmentos con marcas de tiempo.

### Estructura de la Carpeta de Reunión

```
Meetings/
└── 2026-10-01_Revision-Trimestral/
    ├── meeting.json       # Datos estructurados y metadatos
    ├── transcript.md      # Transcripción completa en Markdown
    ├── transcript.txt     # Transcripción en texto plano
    ├── audio.mp3          # Grabación de audio comprimida
    ├── acta.md            # Acta ejecutiva generada con IA (si se solicitó)
    ├── acta.docx          # La misma acta en Word
    ├── acta.pdf           # La misma acta en PDF
    ├── actas/             # Todas las versiones del acta (.md, .docx y .pdf de cada una)
    └── capturas/          # Capturas de pantalla de la ventana (si se activaron)
        ├── 00-00-03_captura_001_2026-10-01_10-00-03.jpg
        ├── 00-12-30_captura_002_2026-10-01_10-12-30.jpg
        └── index.json     # Archivo, instante relativo y absoluto, % de cambio de cada captura
```

---

## 9. Gestión y Almacenamiento de Modelos

En **Configuración > Modelos**:

### Cambio de Directorio de Modelos
- Por defecto, los modelos se almacenan en `%LocalAppData%\DictaMeeting\models\`.
- Si tu unidad `C:` tiene poco espacio libre, puedes reubicar la carpeta a un disco secundario (ej. `D:\AI-Models`). DictaMeeting moverá los archivos descargados de forma segura preservando su integridad.

### Descarga y Eliminación Modular
- Consulta el estado de cada modelo: *No descargado*, *Listo* o *Descargando*.
- Descarga o elimina modelos individualmente con un solo clic.

---

## 10. Idioma de la Interfaz

DictaMeeting incluye soporte bilingüe nativo (**Español** e **Inglés**):
- En la esquina superior derecha, haz clic en el selector de idioma para alternar entre **ES** y **EN**.
- Toda la interfaz se actualiza **al instante sin reiniciar la aplicación**.
- Tu preferencia se almacena y se recordará en los próximos inicios.
