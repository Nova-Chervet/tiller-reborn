"""
tiller_sniff.py - Écoute le Tiller (VID 16d0 / PID 0de0) et affiche chaque rapport HID.

Installation (une seule fois) :
    py -m pip install hidapi

Utilisation :
    py tiller_sniff.py              -> écoute et affiche les rapports
    py tiller_sniff.py --list       -> liste les interfaces HID du Tiller
    py tiller_sniff.py --send 01 ff 00 00 00 00 00 00
                                    -> envoie 8 octets sur l'endpoint OUT (tests LED)

Pendant l'écoute :
    - les octets qui ont changé depuis le rapport précédent sont en jaune
    - appuie sur une touche (ex. g = tour à gauche, d = droite, t = tap) pour poser
      un repère dans le journal, ça aide à relier une action à un rapport
    - Ctrl+C pour quitter
Tout est aussi enregistré dans tiller_log.csv à côté du script.
"""

import argparse
import csv
import os
import sys
import time

try:
    import hid
except ImportError:
    sys.exit("Il manque hidapi : lance  py -m pip install hidapi")

try:
    import msvcrt  # Windows : lecture clavier non bloquante
except ImportError:
    msvcrt = None

VID, PID = 0x16D0, 0x0DE0
YELLOW, DIM, RESET = "\033[93m", "\033[90m", "\033[0m"
os.system("")  # active les couleurs ANSI dans la console Windows


def find_interfaces():
    return [d for d in hid.enumerate(VID, PID)]


def open_device():
    devs = find_interfaces()
    if not devs:
        sys.exit("Tiller introuvable. Il est bien branché ? (VID 16d0 / PID 0de0)")
    last_err = None
    for d in devs:
        dev = hid.device()
        try:
            dev.open_path(d["path"])
            dev.set_nonblocking(True)
            print(f"Ouvert : {d.get('manufacturer_string')} / {d.get('product_string')} "
                  f"(interface {d.get('interface_number')}, usage_page 0x{d.get('usage_page', 0):04x})")
            return dev
        except OSError as e:
            last_err = e
    sys.exit(f"Impossible d'ouvrir le Tiller : {last_err}\n"
             "Si Windows le voit comme clavier/souris, il le verrouille ; dis-le moi, on passera par Zadig + libusb.")


def fmt(data, prev):
    out = []
    for i, b in enumerate(data):
        s = f"{b:02x}"
        if prev is not None and (i >= len(prev) or prev[i] != b):
            s = f"{YELLOW}{s}{RESET}"
        out.append(s)
    return " ".join(out)


def listen():
    dev = open_device()
    log_path = os.path.join(os.path.dirname(os.path.abspath(__file__)), "tiller_log.csv")
    t0 = time.perf_counter()
    prev = None
    n = 0
    with open(log_path, "w", newline="") as f:
        w = csv.writer(f, delimiter=";")
        w.writerow(["t_ms", "type", "hex"])
        print(f"Écoute en cours (journal : {log_path}). Tourne, tape... Ctrl+C pour quitter.\n")
        try:
            while True:
                data = dev.read(64)
                t = (time.perf_counter() - t0) * 1000
                if data:
                    n += 1
                    print(f"{DIM}{t:9.0f} ms  #{n:<4}{RESET} {fmt(data, prev)}")
                    w.writerow([f"{t:.0f}", "rapport", " ".join(f"{b:02x}" for b in data)])
                    f.flush()
                    prev = data
                if msvcrt and msvcrt.kbhit():
                    k = msvcrt.getwch()
                    print(f"{DIM}---------- repère [{k}] ----------{RESET}")
                    w.writerow([f"{t:.0f}", "repere", k])
                time.sleep(0.002)
        except KeyboardInterrupt:
            print(f"\n{n} rapports reçus. Journal : {log_path}")
        finally:
            dev.close()


def send(hex_bytes):
    payload = [int(x, 16) for x in hex_bytes]
    if len(payload) > 8:
        sys.exit("L'endpoint OUT fait 8 octets max.")
    payload += [0] * (8 - len(payload))
    dev = open_device()
    # Sous Windows, hidapi attend l'ID de rapport en premier octet (0 s'il n'y en a pas)
    n = dev.write([0x00] + payload)
    print(f"Envoyé ({n} octets) : {' '.join(f'{b:02x}' for b in payload)}")
    dev.close()


def main():
    p = argparse.ArgumentParser(description="Sniffer pour le Tiller")
    p.add_argument("--list", action="store_true", help="liste les interfaces HID du Tiller")
    p.add_argument("--send", nargs="+", metavar="HEX", help="octets à envoyer sur l'endpoint OUT")
    a = p.parse_args()
    if a.list:
        devs = find_interfaces()
        if not devs:
            print("Aucun Tiller détecté.")
        for d in devs:
            print({k: d[k] for k in ("path", "interface_number", "usage_page", "usage",
                                     "manufacturer_string", "product_string", "serial_number")})
    elif a.send:
        send(a.send)
    else:
        listen()


if __name__ == "__main__":
    main()
