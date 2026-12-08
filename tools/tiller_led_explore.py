"""
tiller_led_explore.py - Console interactive pour explorer la LED du Tiller.

    py tiller_led_explore.py

Commandes (tape puis Entrée) :
    30 ff            -> envoie ces octets (complétés par des 00 jusqu'à 8)
    base 30 ff       -> définit le modèle utilisé par "sweep"
    sweep 1          -> fait varier l'octet n°1 du modèle de 00 à ff, automatiquement
                        ESPACE = repère (la LED vient de changer), q = arrêter le balayage
    pas 0.3          -> durée de chaque valeur pendant un balayage (secondes, défaut 0.3)
    step 1           -> incrément du balayage (défaut 1 ; 16 pour aller vite)
    prefix 30 01     -> envoyé avant chaque valeur du balayage (prefix off pour enlever)
    range 00 ff      -> plage du balayage (hexa)
    note <texte>     -> ajoute une note dans le journal
    quit             -> quitter
Tout est enregistré dans tiller_explore_log.csv.
"""

import csv
import os
import sys
import time

try:
    import hid
except ImportError:
    sys.exit("Il manque hidapi : lance  py -m pip install hidapi")
import msvcrt

VID, PID = 0x16D0, 0x0DE0
HERE = os.path.dirname(os.path.abspath(__file__))
N = 8


def hx(p):
    return " ".join(f"{b:02x}" for b in p)


def parse(tokens):
    p = [int(t, 16) for t in tokens][:N]
    return p + [0] * (N - len(p))


def open_dev():
    devs = hid.enumerate(VID, PID)
    if not devs:
        sys.exit("Tiller introuvable.")
    d = hid.device()
    d.open_path(devs[0]["path"])
    d.set_nonblocking(True)
    return d


def main():
    dev = open_dev()
    base = [0x30, 0xFF] + [0] * (N - 2)
    pas, step = 0.3, 1
    prefix = None           # sent before each sweep value (e.g. 30 01 to switch the LED on)
    lo, hi = 0, 255         # sweep range
    f = open(os.path.join(HERE, "tiller_explore_log.csv"), "a", newline="")
    log = csv.writer(f, delimiter=";")

    def send(p, quiet=False):
        n = dev.write([0] + p)
        log.writerow([f"{time.time():.3f}", "envoi", hx(p), n])
        f.flush()
        if not quiet:
            print(f"   -> {hx(p)}  (retour {n})")
        return n

    print(__doc__.split("Commandes")[1])
    print(f"Modèle actuel : {hx(base)}")
    while True:
        try:
            line = input("tiller> ").strip()
        except (EOFError, KeyboardInterrupt):
            break
        if not line:
            continue
        parts = line.split()
        cmd = parts[0].lower()
        try:
            if cmd in ("quit", "exit", "q"):
                break
            elif cmd == "base":
                base = parse(parts[1:])
                print(f"   Modèle : {hx(base)}")
            elif cmd == "prefix":
                prefix = None if len(parts) == 1 or parts[1].lower() == "off" else parse(parts[1:])
                print(f"   Préfixe : {hx(prefix) if prefix else 'aucun'}")
            elif cmd == "range":
                lo, hi = int(parts[1], 16), int(parts[2], 16)
                print(f"   Plage : 0x{lo:02x} à 0x{hi:02x}")
            elif cmd == "pas":
                pas = float(parts[1])
            elif cmd == "step":
                step = int(parts[1])
            elif cmd == "note":
                log.writerow([f"{time.time():.3f}", "note", " ".join(parts[1:]), ""])
                f.flush()
            elif cmd == "sweep":
                pos = int(parts[1])
                print(f"   Balayage octet {pos} (ESPACE = repère, q = stop)")
                while msvcrt.kbhit():
                    msvcrt.getwch()
                marks = []
                for v in range(lo, hi + 1, step):
                    p = list(base)
                    p[pos] = v
                    if prefix:
                        send(prefix, quiet=True)
                        time.sleep(0.05)
                    send(p, quiet=True)
                    print(f"\r   octet {pos} = {v:3d} (0x{v:02x})   {hx(p)}   ", end="", flush=True)
                    t0 = time.perf_counter()
                    stop = False
                    while time.perf_counter() - t0 < pas:
                        if msvcrt.kbhit():
                            k = msvcrt.getwch().lower()
                            if k == " ":
                                marks.append(v)
                                log.writerow([f"{time.time():.3f}", "repere", hx(p), ""])
                                f.flush()
                                print(f"\n   * repère à 0x{v:02x}")
                            elif k == "q":
                                stop = True
                                break
                        time.sleep(0.01)
                    if stop:
                        break
                print(f"\n   Repères : {', '.join(f'0x{m:02x}' for m in marks) or 'aucun'}")
            else:
                send(parse(parts))
        except (ValueError, IndexError) as e:
            print("   Commande pas comprise :", e)
        except OSError as e:
            print("   Erreur USB :", e)
    f.close()
    dev.close()


if __name__ == "__main__":
    main()
