"""
timeular_sniff.py - Explore et écoute un cube Timeular (ZEI / Tracker) en Bluetooth Low Energy.

Le script ne suppose rien du protocole : il liste tous les services et
caractéristiques du cube, lit tout ce qui est lisible, puis s'abonne à tout ce
qui envoie des notifications/indications et affiche chaque message reçu.
Il marche donc aussi bien avec le ZEI (Kickstarter) qu'avec le Tracker récent.

Installation (une seule fois) :
    py -m pip install bleak

Utilisation :
    py timeular_sniff.py --scan          -> liste les appareils BLE à portée (15 s)
    py timeular_sniff.py                 -> trouve le cube, liste tout, puis écoute
    py timeular_sniff.py --address AA:BB:CC:DD:EE:FF
                                         -> se connecte à cette adresse précise
    py timeular_sniff.py --pair          -> appaire le cube avec Windows avant de
                                            lire ses services (si la connexion
                                            bloque ou si les abonnements sont refusés)
    py timeular_sniff.py --fresh         -> ignore le cache GATT de Windows
    py timeular_sniff.py --quick         -> saute l'inventaire, écoute tout de suite
Le script se reconnecte tout seul si le cube décroche.
    py timeular_sniff.py --name zei      -> autre bout de nom à chercher

Pendant l'écoute :
    - les octets qui ont changé depuis le message précédent sont en jaune
    - tape le chiffre de la face qui est en haut (1-8, 0 = posé sur le socle)
      juste après l'avoir retournée : ça pose un repère dans le journal et
      permet de relier chaque face à son message
    - Ctrl+C pour quitter
Tout est enregistré dans timeular_log.csv à côté du script.

Si le cube n'apparaît pas : secoue-le ou retourne-le pour le réveiller, et
ferme l'app officielle (ou supprime le cube des appareils Bluetooth de Windows
s'il y est encore appairé avec une ancienne clé).
"""

import argparse
import asyncio
import csv
import os
import sys
import time
from datetime import datetime

try:
    from bleak import BleakClient, BleakScanner
    from bleak.exc import BleakError
except ImportError:
    sys.exit("Il manque bleak : lance  py -m pip install bleak")

try:
    import msvcrt  # Windows : lecture clavier non bloquante
except ImportError:
    msvcrt = None

YELLOW, GREEN, CYAN, DIM, RED, RESET = (
    "\033[93m", "\033[92m", "\033[96m", "\033[90m", "\033[91m", "\033[0m")
os.system("")  # active les couleurs ANSI dans la console Windows

HERE = os.path.dirname(os.path.abspath(__file__))
LOG_PATH = os.path.join(HERE, "timeular_log.csv")

DEFAULT_NAMES = ["timeular", "zei", "tracker", "early"]

# Pistes connues, NON vérifiées : servent seulement à annoter l'affichage.
HINTS = {
    "c7e70010-c847-11e6-8175-8c89a55d403c": "service orientation (confirmé sur ZEI)",
    "c7e70011-c847-11e6-8175-8c89a55d403c": "accéléromètre brut x,y,z int32 ? (piste)",
    "c7e70012-c847-11e6-8175-8c89a55d403c": "face du dessus, 1 octet (confirmé sur ZEI)",
    "0000180f-0000-1000-8000-00805f9b34fb": "Battery Service (standard)",
    "00002a19-0000-1000-8000-00805f9b34fb": "Battery Level, en % (standard)",
    "0000180a-0000-1000-8000-00805f9b34fb": "Device Information (standard)",
    "00002a29-0000-1000-8000-00805f9b34fb": "Fabricant (standard)",
    "00002a24-0000-1000-8000-00805f9b34fb": "Modèle (standard)",
    "00002a25-0000-1000-8000-00805f9b34fb": "Numéro de série (standard)",
    "00002a26-0000-1000-8000-00805f9b34fb": "Version firmware (standard)",
    "00002a27-0000-1000-8000-00805f9b34fb": "Version matériel (standard)",
    "00002a28-0000-1000-8000-00805f9b34fb": "Version logiciel (standard)",
}

START = time.time()
ALL_CHANNELS = False
log_file = None
log = None


def open_log():
    global log_file, log
    new = not os.path.exists(LOG_PATH)
    log_file = open(LOG_PATH, "a", newline="", encoding="utf-8")
    log = csv.writer(log_file, delimiter=";")
    if new:
        log.writerow(["horodatage", "secondes", "type", "uuid", "handle", "hex", "note"])


def write_log(kind, uuid="", handle="", data=b"", note=""):
    if log is None:
        return
    log.writerow([datetime.now().isoformat(timespec="milliseconds"),
                  f"{time.time() - START:.3f}", kind, uuid, handle,
                  data.hex(" ") if data else "", note])
    log_file.flush()


def hint(uuid):
    h = HINTS.get(str(uuid).lower())
    return f" {CYAN}<- {h}{RESET}" if h else ""


def printable(data):
    s = "".join(chr(b) if 32 <= b < 127 else "." for b in data)
    return s if any(32 <= b < 127 for b in data) else ""


def name_matches(name, wanted):
    n = (name or "").lower()
    return any(w in n for w in wanted)


async def scan(seconds, wanted):
    print(f"Scan BLE pendant {seconds} s... (retourne le cube pour le réveiller)\n")
    found = await BleakScanner.discover(timeout=seconds, return_adv=True)
    rows = sorted(found.values(), key=lambda x: -(x[1].rssi or -999))
    for dev, adv in rows:
        name = adv.local_name or dev.name or "(sans nom)"
        mark = f"{GREEN}  <== candidat{RESET}" if name_matches(name, wanted) else ""
        print(f"{dev.address}  RSSI {adv.rssi:>4}  {name}{mark}")
        for cid, payload in (adv.manufacturer_data or {}).items():
            print(f"{DIM}    fabricant 0x{cid:04x} : {payload.hex(' ')}{RESET}")
        for su in adv.service_uuids or []:
            print(f"{DIM}    service annoncé : {su}{RESET}{hint(su)}")
        write_log("scan", "", "", b"", f"{dev.address} {name} rssi={adv.rssi}")
    print(f"\n{len(rows)} appareil(s). Relance sans --scan (ou avec --address) pour te connecter.")


async def find_device(address, wanted, seconds=20):
    if address:
        print(f"Recherche de {address}...")
        dev = await BleakScanner.find_device_by_address(address, timeout=seconds)
    else:
        print(f"Recherche d'un appareil dont le nom contient {wanted}... "
              f"(retourne le cube pour le réveiller)")
        dev = await BleakScanner.find_device_by_filter(
            lambda d, adv: name_matches(adv.local_name or d.name, wanted), timeout=seconds)
    if dev is None:
        sys.exit(f"{RED}Cube introuvable.{RESET} Essaie  py timeular_sniff.py --scan  "
                 f"pour voir ce qui est à portée.")
    print(f"Trouvé : {dev.name} ({dev.address})")
    return dev


async def dump_gatt(client):
    """Liste services / caractéristiques / descripteurs et lit tout ce qui est lisible."""
    print(f"\n{GREEN}=== Services et caractéristiques ==={RESET}")
    notifiable = []
    for service in client.services:
        print(f"\nService {service.uuid}  ({service.description}){hint(service.uuid)}")
        write_log("service", service.uuid, service.handle, b"", service.description)
        for ch in service.characteristics:
            props = ",".join(ch.properties)
            print(f"  Carac. {ch.uuid}  handle 0x{ch.handle:04x}  [{props}]"
                  f"{hint(ch.uuid)}")
            note = props
            if "read" in ch.properties:
                try:
                    val = bytes(await client.read_gatt_char(ch))
                    txt = printable(val)
                    print(f"      valeur : {val.hex(' ') or '(vide)'}"
                          f"{DIM}  {txt}{RESET}" if txt else
                          f"      valeur : {val.hex(' ') or '(vide)'}")
                    write_log("read", ch.uuid, ch.handle, val, props)
                    note = None
                except Exception as e:  # lecture refusée (auth ?) ou autre
                    print(f"      {RED}lecture refusée : {e}{RESET}")
                    write_log("read-error", ch.uuid, ch.handle, b"", str(e))
                    note = None
            if note is not None:
                write_log("carac", ch.uuid, ch.handle, b"", note)
            for desc in ch.descriptors:
                try:
                    dval = bytes(await client.read_gatt_descriptor(desc.handle))
                    print(f"{DIM}      descripteur {desc.uuid} : {dval.hex(' ')}"
                          f"  {printable(dval)}{RESET}")
                except Exception:
                    print(f"{DIM}      descripteur {desc.uuid}{RESET}")
            if "notify" in ch.properties or "indicate" in ch.properties:
                notifiable.append(ch)
    return notifiable


async def listen(client, notifiable):
    last = {}

    def on_data(ch, data):
        data = bytes(data)
        prev = last.get(ch.handle)
        parts = []
        for i, b in enumerate(data):
            changed = prev is None or i >= len(prev) or prev[i] != b
            parts.append(f"{YELLOW}{b:02x}{RESET}" if changed and prev is not None
                         else f"{b:02x}")
        last[ch.handle] = data
        extra = ""
        if len(data) == 1 and data[0] <= 10:
            extra = f"  {CYAN}(valeur {data[0]} : une face ?){RESET}"
        t = time.time() - START
        print(f"{DIM}{t:8.3f}s{RESET}  {str(ch.uuid)[:8]} h0x{ch.handle:04x}  "
              f"{' '.join(parts)}{extra}")
        write_log("notify", ch.uuid, ch.handle, data)

    # La face d'abord (c'est ce qui compte), puis la batterie. Les autres canaux
    # seulement avec --all : s'abonner à c7e70021 a fait décrocher le ZEI.
    ORIENT = "c7e70012-c847-11e6-8175-8c89a55d403c"
    BATT = "00002a19-0000-1000-8000-00805f9b34fb"
    order = {ORIENT: 0, BATT: 1}
    notifiable = sorted(notifiable, key=lambda c: order.get(str(c.uuid).lower(), 9))
    if not ALL_CHANNELS:
        skipped = [c for c in notifiable if str(c.uuid).lower() not in order]
        notifiable = [c for c in notifiable if str(c.uuid).lower() in order]
        for c in skipped:
            print(f"{DIM}  ignoré (relance avec --all pour l'essayer) : {c.uuid}{RESET}")

    subscribed = 0
    print(f"\n{GREEN}=== Abonnements ==={RESET}")
    for ch in notifiable:
        try:
            await client.start_notify(ch, on_data)
            print(f"  abonné : {ch.uuid}{hint(ch.uuid)}")
            subscribed += 1
        except Exception as e:
            print(f"  {RED}refusé : {ch.uuid} -> {e}{RESET}")
            write_log("subscribe-error", ch.uuid, ch.handle, b"", str(e))
    if not subscribed:
        print(f"\n{RED}Aucun abonnement accepté.{RESET} Relance avec --pair : "
              f"le cube exige peut-être un appairage.")
        return

    print(f"\n{GREEN}Écoute...{RESET} Retourne le cube, puis tape le chiffre de la face "
          f"du dessus (0 = socle). Ctrl+C pour quitter.\n")
    while client.is_connected:
        if msvcrt and msvcrt.kbhit():
            ch = msvcrt.getwch()
            if ch.isdigit():
                t = time.time() - START
                print(f"{GREEN}{t:8.3f}s  ---- repère : face {ch} en haut ----{RESET}")
                write_log("mark", "", "", b"", f"face {ch}")
            elif ch.isprintable():
                print(f"{GREEN}---- repère : {ch} ----{RESET}")
                write_log("mark", "", "", b"", ch)
        await asyncio.sleep(0.05)
    print(f"{RED}Le cube s'est déconnecté.{RESET}")


async def connect_and_listen(dev, args, attempt, quick=False):
    def on_disconnect(_client):
        write_log("info", "", "", b"", "déconnecté")

    kwargs = {"timeout": 20, "disconnected_callback": on_disconnect}
    if args.fresh:
        # Windows ne réutilise pas un vieux cache GATT (peut bloquer sur de vieux appareils)
        kwargs["winrt"] = {"use_cached_services": False}
    if args.pair:
        kwargs["pair"] = True  # appairage AVANT la lecture des services
    print(f"Connexion (essai {attempt}, cache {'désactivé' if args.fresh else 'autorisé'}"
          f"{', avec appairage' if args.pair else ''})... garde le cube en main et "
          f"retourne-le de temps en temps pour qu'il reste éveillé.")
    try:
        client_cm = BleakClient(dev, **kwargs)
    except TypeError:
        kwargs.pop("pair", None)  # vieille version de bleak : pas d'appairage au constructeur
        client_cm = BleakClient(dev, **kwargs)
    async with client_cm as client:
        print(f"{GREEN}Connecté.{RESET}")
        write_log("info", "", "", b"", f"connecté à {dev.address} {dev.name}")
        if args.pair and "pair" not in kwargs:
            try:
                ok = await client.pair()
                print(f"Appairage : {'OK' if ok else 'refusé'}")
                write_log("info", "", "", b"", f"pair={ok}")
            except Exception as e:
                print(f"{RED}Appairage impossible : {e}{RESET}")
                write_log("info", "", "", b"", f"pair-error {e}")
        if quick:
            notifiable = []
            for u in ("c7e70012-c847-11e6-8175-8c89a55d403c",
                      "00002a19-0000-1000-8000-00805f9b34fb"):
                ch = client.services.get_characteristic(u)
                if ch is not None:
                    notifiable.append(ch)
            orient = client.services.get_characteristic("c7e70012-c847-11e6-8175-8c89a55d403c")
            if orient is not None:
                try:
                    v = bytes(await client.read_gatt_char(orient))
                    print(f"Face actuelle : {v.hex(' ')}")
                    write_log("read", orient.uuid, orient.handle, v, "face (reconnexion)")
                except Exception as e:
                    print(f"{RED}lecture de la face refusée : {e}{RESET}")
        else:
            notifiable = await dump_gatt(client)
        await listen(client, notifiable)
        return True


async def run(args):
    wanted = [args.name.lower()] if args.name else DEFAULT_NAMES
    if args.scan:
        await scan(args.seconds, wanted)
        return

    dev = await find_device(args.address, wanted)
    tries = 3
    failures = 0
    sessions = 0
    while True:
        try:
            # inventaire complet la première fois, ensuite reconnexion rapide
            await connect_and_listen(dev, args, failures + 1,
                                     quick=args.quick or sessions > 0)
            sessions += 1
            failures = 0
            print(f"{CYAN}Reconnexion automatique... (Ctrl+C pour arrêter){RESET}")
            write_log("info", "", "", b"", "reconnexion")
        except (asyncio.TimeoutError, TimeoutError, BleakError, OSError) as e:
            failures += 1
            msg = str(e) or type(e).__name__
            print(f"{RED}Échec de la connexion : {msg}{RESET}")
            write_log("connect-error", "", "", b"", msg)
            if failures >= tries:
                break
            print("Nouvel essai dans 2 s...")
            await asyncio.sleep(2)
        try:
            dev = await find_device(args.address or dev.address, wanted)
        except SystemExit:
            failures += 1
            if failures >= tries:
                break
    print(f"\n{RED}Toujours pas.{RESET} Essaie dans cet ordre :")
    if not args.pair:
        print("  1. py timeular_sniff.py --address " + dev.address + " --pair")
    if not args.fresh:
        print("  2. la même commande avec --fresh en plus")
    print("  3. Paramètres Windows > Bluetooth : supprime le ZEI s'il est listé, puis réessaie")


def main():
    p = argparse.ArgumentParser(description="Explore et écoute un cube Timeular en BLE.")
    p.add_argument("--scan", action="store_true", help="liste les appareils BLE à portée")
    p.add_argument("--seconds", type=int, default=15, help="durée du scan (défaut 15)")
    p.add_argument("--address", help="adresse Bluetooth du cube (voir --scan)")
    p.add_argument("--name", help="bout de nom à chercher (défaut : timeular, zei, tracker, early)")
    p.add_argument("--pair", action="store_true", help="appaire le cube avec Windows avant de lire ses services")
    p.add_argument("--fresh", action="store_true", help="ignore le cache GATT de Windows (relit tout le cube)")
    p.add_argument("--quick", action="store_true",
                   help="saute l'inventaire complet : lit la face et écoute tout de suite")
    p.add_argument("--all", action="store_true",
                   help="s'abonne aussi aux canaux inconnus (a fait décrocher le ZEI)")
    args = p.parse_args()
    global ALL_CHANNELS
    ALL_CHANNELS = args.all
    open_log()
    write_log("info", "", "", b"", "début " + " ".join(sys.argv[1:]))
    try:
        asyncio.run(run(args))
    except KeyboardInterrupt:
        print("\nArrêt.")
    except BleakError as e:
        print(f"{RED}Erreur Bluetooth : {e}{RESET}")
        print("Vérifie que le Bluetooth de Windows est activé et que l'app officielle est fermée.")
    finally:
        write_log("info", "", "", b"", "fin")
        if log_file:
            log_file.close()
        print(f"Journal : {LOG_PATH}")


if __name__ == "__main__":
    main()
