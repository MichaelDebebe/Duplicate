# Duplicate – använd iPaden som extra skärm till Windows

Egen app i stil med Duet Display. iPaden kopplas in med USB‑C-kabel och blir en riktig
extra skärm i Windows, med touch (scrolla, nyp, tryck) tillbaka till datorn.

```
 Windows                                                     iPad
 ┌───────────────────────────────┐   USB-kabel (usbmux)   ┌─────────────────────┐
 │ Virtual Display Driver        │                        │ DuetPad (Swift)     │
 │   └ extra "låtsasskärm"       │  H.264-bild  ───────▶  │  hårdvaruavkodning  │
 │ DuetHost.exe                  │                        │  AVSampleBuffer...  │
 │   ├ ffmpeg ddagrab + H.264    │  ◀───────  touch       │  touch → x,y 0..1   │
 │   └ touch-injektion i Windows │                        │                     │
 └───────────────────────────────┘                        └─────────────────────┘
```

* `host/` – Windows-appen (C#/.NET 8). Fångar skärmen med ffmpeg (Desktop Duplication),
  kodar H.264 med låg fördröjning och skickar via Apples USB-tjänst (usbmux, port 27015)
  till port 47800 på iPaden. Touch från iPaden blir riktiga Windows-touchhändelser.
* `ipad/` – iPad-appen (SwiftUI). Byggs i molnet av GitHub Actions, ingen Mac behövs.

## Installera (en gång)

### På datorn
1. **iTunes** från apple.com (inte Microsoft Store-versionen, Sideloadly behöver den
   "vanliga"). Den installerar *Apple Mobile Device Service*, som DuetHost använder för USB.
   Koppla in iPaden och tryck **Lita på** på iPaden.
2. **ffmpeg**: öppna PowerShell och kör `winget install Gyan.FFmpeg` (version 6 eller nyare).
3. **Virtual Display Driver**: ladda ner senaste versionen från
   <https://github.com/VirtualDrivers/Virtual-Display-Driver/releases> och installera.
   Ställ in en upplösning som passar iPaden (DuetHost skriver ut iPadens exakta upplösning
   när den ansluter, t.ex. 2360×1640). Placera skärmen där du vill i
   *Inställningar → System → Bildskärm*.
4. **DuetHost.exe**: ladda ner `DuetHost-windows` från senaste körningen under
   *Actions* i det här repot.

### På iPaden
1. Ladda ner `DuetPad-ipa` från samma Actions-körning och packa upp `DuetPad.ipa`.
2. Installera **Sideloadly** (<https://sideloadly.io>), dra in `DuetPad.ipa`,
   välj iPaden och logga in med ditt Apple-ID.
   Med ett gratis Apple-ID gäller signeringen i 7 dagar, sen kör du Sideloadly igen.
3. På iPaden: *Inställningar → Integritet och säkerhet → Utvecklarläge* på, och
   *Inställningar → Allmänt → VPN och enhetshantering* → lita på ditt Apple-ID.

## Använda
1. Öppna **DuetPad** på iPaden och koppla in kabeln.
2. Kör `DuetHost.exe` på datorn. Utan argument skickas den sist tillagda skärmen,
   vilket oftast är den virtuella. Bilden dyker upp på iPaden.

Användbara flaggor:

| Flagga | Vad den gör |
|---|---|
| `--list` | visar alla skärmar med nummer |
| `--display 2` | välj skärm |
| `--encoder h264_nvenc` | NVIDIA-grafikkort (snabbast). `h264_amf` för AMD, `h264_qsv` för Intel |
| `--fps 60 --bitrate 20M` | bildfrekvens och kvalitet |
| `--mouse` | musklick i stället för touch |
| `--ip 192.168.1.23` | testa över Wi‑Fi i stället för USB |

## Felsökning
* *"Når inte Apple Mobile Device Service"* → iTunes saknas, eller tjänsten är stoppad.
* *"iPaden svarade inte, är DuetPad-appen öppen?"* → öppna appen och håll den i förgrunden.
* Svart bild men "Ansluten" → testa `--encoder libx264`, och kolla ffmpeg-raderna i fönstret.
* Ryckigt → sänk `--bitrate` eller `--fps 30`, eller använd hårdvarukodare.
