# Guida di S-DrawLink

## Che cos'è S-DrawLink
S-DrawLink trasforma un Surface (o un altro tablet Windows con penna) in una **tavoletta grafica con schermo** per il tuo PC. Il Surface mostra un monitor del PC; quello che fai con la penna e con le dita arriva al PC con il minor ritardo possibile.
- La penna funziona come su una tavoletta vera: **pressione**, **inclinazione**, **gomma** e **tasto laterale**.
[installer]
- Puoi scegliere quale monitor del PC vedere, oppure usare il Surface come **secondo monitor**.
[fine]
[store]
- Puoi scegliere quale monitor del PC vedere.
[fine]
- Il collegamento avviene via **cavo** o sulla stessa rete **Wi-Fi**.

## Cosa serve
- Un PC con Windows 10 (versione 1809 o successiva) o Windows 11.
- Un Surface o un tablet Windows con penna.
- S-DrawLink installato su **entrambi**: sul PC si usa l'app **S-DrawLink**, sul Surface l'app **S-DrawLink Surface**.
- PC e Surface collegati con un cavo di rete oppure alla stessa rete Wi-Fi.
> Dal Microsoft Store si installano tutte e due le app insieme: sul PC apri «S-DrawLink», sul Surface «S-DrawLink Surface».

## Primo collegamento
1. Sul PC avvia **S-DrawLink**. Resta attivo nell'area di notifica, accanto all'orologio.
2. Sul Surface avvia **S-DrawLink Surface**: dopo pochi secondi il PC compare nell'elenco.
3. Scegli il PC e tocca **Connetti**.
4. La prima volta il PC mostra un **codice a 6 cifre**: inseriscilo sul Surface e tocca **Conferma**. Le volte successive la connessione è diretta.
> Se il PC non compare, tocca **Inserisci un indirizzo a mano** e scrivi l'indirizzo IP che trovi sul PC nella pagina **Informazioni › Questo PC**.

## Cavo o rete
Il ritardo dipende soprattutto dal collegamento:
- **Due adattatori USB-C → Ethernet con un cavo di rete**: circa 1 ms. È la soluzione più stabile e non serve configurare nulla.
- **Cavo Thunderbolt 4 / USB4**, se PC e Surface lo supportano: circa 1 ms.
- **Wi-Fi a 5 o 6 GHz con il PC collegato al router via cavo**: 3–10 ms.
- **PC e Surface entrambi in Wi-Fi**: 5–20 ms, con qualche picco.
Un normale cavo USB-C tra PC e Surface **non** crea una rete: servono gli adattatori Ethernet o un cavo Thunderbolt/USB4. Nell'elenco dei PC S-DrawLink indica il tipo di collegamento e consiglia quello via cavo, quando c'è.

## La barra strumenti del Surface
Sul lato dello schermo c'è una barra con i comandi più usati:
- **Solo penna / Penna + dita**: sceglie se le dita agiscono sul PC.
- **Annulla** e **Ripeti**: inviano Ctrl+Z e Ctrl+Y al programma in primo piano.
- **Ctrl, Shift, Alt**: restano premuti finché non li tocchi di nuovo (per esempio Shift per tracciare linee dritte).
- **Tastiera**: apre la tastiera del Surface; i tasti arrivano al PC. Funziona anche la Type Cover.
[installer]
- **Monitor**: sceglie il monitor del PC o attiva il secondo monitor.
[fine]
[store]
- **Monitor**: sceglie il monitor del PC.
[fine]
- **Impostazioni**: barra laterale, dita, inchiostro anticipato, barra di stato, lato della barra, lingua, guida.
- **Disconnetti**: chiude la sessione.
In **Impostazioni › Barra laterale** puoi scegliere se tenerla **sempre visibile**, **nascosta** o **automatica**: in automatico dopo qualche secondo resta solo una linguetta, e la barra ricompare quando avvicini la penna al bordo o tocchi la linguetta.

## Penna e dita
### Solo penna
Le dita non agiscono sul PC: puoi appoggiare la mano sullo schermo mentre disegni.
### Penna + dita
La penna scrive e clicca, le dita toccano, zoomano e spostano. Il palmo viene ignorato: quando la penna è vicina allo schermo, quando l'area di contatto è troppo grande e quando il Surface lo riconosce come palmo.
### Come arrivano le dita al PC
In **Impostazioni › Dita** scegli tra:
- **Touch nativo**: il programma sul PC riceve dita vere (zoom e rotazione in Photoshop, Krita, OneNote…).
- **Gesti come mouse**, per i programmi che non gestiscono il touch: tocco = clic, tieni premuto = clic destro, uno o due dita = scorrimento, pizzico = zoom.
### Impostazioni della penna sul PC
Nella pagina **Penna e touch** del PC puoi attivare o disattivare pressione, inclinazione, cursore in hover e rifiuto del palmo, e regolare la **curva di pressione** (morbida o dura).
> Alcuni programmi leggono la penna solo con Wintab, il vecchio driver Wacom. Per avere la pressione, nelle loro preferenze scegli **Windows Ink**.

## Scrivere senza ritardo
- **Inchiostro anticipato**: il Surface disegna subito una linea sottile sotto la penna, che sparisce appena l'immagine del PC contiene il tratto vero. Si attiva o disattiva in **Impostazioni › Inchiostro anticipato**.
- La **barra di stato** in alto mostra il ritardo reale **penna → schermo**, i fotogrammi al secondo e la codifica video.
- Sul PC, nella pagina **Schermo**, la **Priorità** decide tra **latenza minima** e **massima nitidezza**. **Automatica** parte dalla nitidezza e passa alla latenza se il Surface non riesce a stare al passo.
- Se l'immagine va a scatti, abbassa i fotogrammi al secondo o la banda massima, oppure usa il cavo.

[installer]
## Monitor e secondo monitor
[fine]
[store]
## Monitor
[fine]
### Scegliere il monitor
Tocca **Monitor** sulla barra del Surface, oppure clicca un monitor nella pagina **Connessione** del PC. La penna lavora sempre con la precisione piena di quel monitor.
[installer]
### Il Surface come secondo monitor
S-DrawLink può aggiungere a Windows un monitor con la risoluzione del Surface, così estendi il desktop invece di replicarlo. Serve il **Virtual Display Driver**, gratuito e open source:
1. Sul PC apri **Informazioni › Surface come secondo monitor** e premi **Installa il driver**. Conferma le richieste di Windows; se compare il programma «Virtual Driver Control», premi **Install Driver**.
2. Premi **Verifica di nuovo**: il driver deve risultare installato.
3. Sul Surface tocca **Monitor › Usa il Surface come secondo monitor**. La prima volta Windows chiede **una sola volta** la conferma di amministratore.
4. Trascina le finestre sul nuovo monitor come su un monitor vero.
Quando il Surface si scollega il monitor virtuale si spegne (si può disattivare). La scala del nuovo monitor si regola in Windows, in **Impostazioni › Schermo**.
[fine]

## Appunti condivisi
Copi sul PC e incolli sul Surface, e viceversa: testo e immagini fino a 16 MB. Si disattiva sul PC in **Informazioni › Appunti condivisi**.

## Impostazioni sul PC
- **Connessione**: stato del collegamento, codice di abbinamento, ritardo della penna e del video, monitor condiviso.
- **Schermo**: codificatore video, colore (4:4:4 o 4:2:0), priorità, fotogrammi al secondo, risoluzione del video, banda massima. Le modifiche valgono subito.
- **Penna e touch**: pressione, inclinazione, cursore in hover, rifiuto del palmo, curva di pressione.
- **Scorciatoie**: cosa fanno i comandi della barra del Surface.
[installer]
- **Informazioni**: versione, lingua, avvio con Windows, appunti, secondo monitor, indirizzi di rete, strumenti.
[fine]
[store]
- **Informazioni**: versione, lingua, avvio con Windows, appunti, indirizzi di rete, strumenti.
[fine]

## Avvio e area di notifica
- S-DrawLink sul PC può partire da solo all'accesso a Windows, in background: attivalo in **Informazioni › Avvio**.
- Chiudendo la finestra resta attivo nell'area di notifica, accanto all'orologio. Clic sull'icona per riaprirlo, tasto destro › **Esci da S-DrawLink** per chiuderlo.
- Nella versione del Microsoft Store l'avvio automatico si può gestire anche da **Impostazioni di Windows › App › Avvio**.

## Lingua
S-DrawLink è in italiano e in inglese. Con **Automatica** usa la lingua scelta durante l'installazione o quella di Windows.
- Sul PC: **Informazioni › Lingua**.
- Sul Surface: **Impostazioni › Lingua** sulla barra, oppure il collegamento **Lingua** nella schermata di connessione.

## Limiti noti
[installer]
- Per controllare programmi avviati **come amministratore**, avvia anche S-DrawLink sul PC come amministratore: è una regola di sicurezza di Windows.
[fine]
[store]
- I programmi avviati **come amministratore** non si possono controllare dal Surface: è una regola di sicurezza di Windows.
[fine]
- Lo schermo di blocco e le richieste di conferma di Windows (UAC) non vengono mostrati sul Surface.
- Sui monitor ruotati in verticale l'immagine sul Surface non viene ruotata.

## Risoluzione dei problemi
### Il Surface non trova il PC
- Controlla che S-DrawLink sia aperto sul PC (icona accanto all'orologio).
- Controlla che PC e Surface siano sulla stessa rete o collegati via cavo.
[installer]
- Sul PC apri **Informazioni › Consenti nel firewall**.
[fine]
[store]
- La regola del firewall è già inclusa. Se Windows mostra un avviso del firewall, consenti l'accesso.
[fine]
- Prova **Inserisci un indirizzo a mano** con l'indirizzo mostrato sul PC in **Informazioni › Questo PC**.
### L'immagine va a scatti o è in ritardo
Usa il cavo, oppure abbassa fotogrammi al secondo e banda massima nella pagina **Schermo** del PC. In Wi-Fi preferisci la rete a 5 o 6 GHz.
### L'immagine è poco nitida
Nella pagina **Schermo** del PC scegli **Massima nitidezza** e colore **Automatico (4:4:4 se possibile)**. Controlla nella pagina **Connessione** cosa indica la voce **Codifica**.
### La penna non ha pressione in un programma
Nelle preferenze del programma scegli **Windows Ink** al posto di Wintab, e controlla che la pressione sia attiva nella pagina **Penna e touch** del PC.
### Versioni diverse
PC e Surface devono avere la stessa versione di S-DrawLink: aggiorna entrambi.
### File di log
Sul PC: **Informazioni › Apri cartella dei log**. Allega i log quando segnali un problema.

## Privacy e informazioni
- S-DrawLink collega solo il tuo PC e il tuo Surface: immagini, penna e appunti viaggiano direttamente tra i due dispositivi, sulla tua rete. Nessun dato viene inviato ad altri.
- Il codice di abbinamento impedisce ad altri dispositivi di collegarsi al tuo PC senza permesso.
- Porte usate: TCP 47800 (controllo e video), UDP 47801 (penna e touch), UDP 47802 (ricerca dei PC).
- S-DrawLink è software libero con licenza GNU GPL 3: il codice sorgente è su github.com/stefcar/S-DrawLink.
- Il video usa le librerie FFmpeg (ffmpeg.org); la licenza è nel file FFmpeg-LICENSE.txt nella cartella del programma.
- © Stefano C. — Contatti: esc.softsolutions@gmail.com
