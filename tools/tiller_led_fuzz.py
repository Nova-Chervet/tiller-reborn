"""
tiller_led_fuzz.py - Recherche rapide de la commande LED du Tiller.

Utilisation :
    py tiller_led_fuzz.py            -> série rapide (~2000 commandes, ~1 min)
    py tiller_led_fuzz.py --long     -> ajoute la série longue (65 536 commandes à 2 octets, ~25 min)
    py tiller_led_fuzz.py --delai 40 -> ms entre deux commandes (défaut 25)

Pendant la série :
    ESPACE = la LED vient de changer  -> le script s'arrête et cherche le coupable
    q      = quitter
Quand le script cherche le coupable, il te demande de débrancher/rebrancher le
Tiller pour remettre la LED à zéro, puis il rejoue lentement les dernières
commandes : appuie à nouveau sur ESPACE dès que la LED change.

Résultats :
    tiller_fuzz_log.csv    -> toutes les commandes envoyées, avec l'heure
    tiller_led_found.csv   -> les commandes qui font réagir la LED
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
    import msvcrt
except ImportError:
    sys.exit("Ce script est prévu pour Windows (il utilise msvcrt pour le clavier).")

VID, PID = 0x16D0, 0x0DE0
HERE = os.path.dirname(os.path.abspath(__file__))
N = 8  # taille du rapport OUT


def hx(p):
    return " ".join(f"{b:02x}" for b in p)


# ---------------------------------------------------------------- périphérique

def present():
    return bool(hid.enumerate(VID, PID))


def open_dev():
    devs = hid.enumerate(VID, PID)
    if not devs:
        return None
    d = hid.device()
    d.open_path(devs[0]["path"])
    d.set_nonblocking(True)
    return d


def drain(dev):
    for _ in range(500):
        if not dev.read(64):
            break


def send(dev, p):
    try:
        return dev.write([0x00] + list(p)) > 0
    except Exception:
        return False


def keys():
    out = []
    while msvcrt.kbhit():
        out.append(msvcrt.getwch().lower())
    return out


def reset_led(dev):
    """Demande un débranchement/rebranchement et renvoie un nouveau handle."""
    print("\n>> Débranche puis rebranche le Tiller pour remettre la LED à zéro.")
    print("   (ou appuie sur Entrée si la LED est déjà revenue à son état normal)")
    seen_gone = False
    while True:
        k = keys()
        if "\r" in k and not seen_gone:
            return dev
        if not present():
            if not seen_gone:
                print("   Débranché, j'attends le retour...")
            seen_gone = True
        elif seen_gone:
            try:
                dev.close()
            except Exception:
                pass
            print("   Rebranché. Attends que l'animation RVB soit complètement finie,")
            print("   puis appuie sur Entrée.")
            keys()
            while "\r" not in keys():
                time.sleep(0.05)
            # le Tiller peut s'être re-déconnecté pendant le boot : on attend qu'il soit stable
            for _ in range(100):
                new = open_dev() if present() else None
                if new:
                    keys()
                    print("   OK, c'est reparti.")
                    return new
                time.sleep(0.2)
            print("   Tiller introuvable, débranche/rebranche-le encore une fois.")
            seen_gone = True
        time.sleep(0.2)


# ---------------------------------------------------------------- familles

def families(long_mode):
    fam = []

    def add(name, gen):
        fam.append((name, list(gen)))

    def chk_sum(p):
        p = list(p)
        p[7] = sum(p[:7]) & 0xFF
        return p

    def chk_xor(p):
        p = list(p)
        x = 0
        for b in p[:7]:
            x ^= b
        p[7] = x
        return p

    add("cmd + blanc", ([c, 0xFF, 0xFF, 0xFF, 0, 0, 0, 0] for c in range(256)))
    add("cmd + rouge", ([c, 0xFF, 0x00, 0x00, 0, 0, 0, 0] for c in range(256)))
    add("cmd + blanc + somme", (chk_sum([c, 0xFF, 0xFF, 0xFF, 0, 0, 0, 0]) for c in range(256)))
    add("cmd + blanc + xor", (chk_xor([c, 0xFF, 0xFF, 0xFF, 0, 0, 0, 0]) for c in range(256)))
    add("tout = v", ([v] * N for v in range(256)))
    add("cmd, x, blanc", ([c, 0x01, 0xFF, 0xFF, 0xFF, 0, 0, 0] for c in range(256)))
    add("40 18 + cmd + blanc", ([0x40, 0x18, c, 0xFF, 0xFF, 0xFF, 0, 0] for c in range(256)))
    add("12 c2 0c + cmd + blanc", ([0x12, 0xC2, 0x0C, c, 0xFF, 0xFF, 0xFF, 0] for c in range(256)))
    if long_mode:
        add("2 octets + blanc", ([a, b, 0xFF, 0xFF, 0xFF, 0, 0, 0]
                                 for a in range(256) for b in range(256)))
    return fam


# ---------------------------------------------------------------- logique

def run_fast(dev, name, items, start, delay, log):
    """Envoie items[start:] rapidement. Renvoie ('hit', i) / ('quit', i) / ('lost', i) / ('done', None)."""
    keys()
    t_end = time.perf_counter()
    for i in range(start, len(items)):
        p = items[i]
        ok = send(dev, p)
        log.writerow([f"{time.time():.3f}", name, i, hx(p), "ok" if ok else "ECHEC"])
        if not ok:
            return "lost", i
        if i % 64 == 0:
            drain(dev)
            print(f"\r   {name:<24} {i:>6}/{len(items)}  {hx(p)}", end="", flush=True)
        k = keys()
        if " " in k:
            print()
            return "hit", i
        if "q" in k:
            print()
            return "quit", i
        t_end += delay
        sl = t_end - time.perf_counter()
        if sl > 0:
            time.sleep(sl)
    print(f"\r   {name:<24} {len(items):>6}/{len(items)}  terminé" + " " * 30)
    return "done", None


def ask_yes_no(question):
    print(question + " [o/n] ", end="", flush=True)
    keys()
    while True:
        k = msvcrt.getwch().lower()
        if k in ("o", "n"):
            print(k)
            return k == "o"


def find_culprit(dev, name, items, idx, delay):
    back = int(1.5 / delay) + 5  # ~1,5 s de temps de réaction
    cands = list(range(max(0, idx - back), idx + 1))
    print(f"\n!! Réaction notée. {len(cands)} commandes candidates "
          f"({hx(items[cands[0]])} ... {hx(items[cands[-1]])}).")
    dev = reset_led(dev)
    print("\nJe rejoue les candidates une par une, lentement (1 par seconde).")
    print("Appuie sur ESPACE dès que la LED change.\n")
    keys()
    found = None
    for j in cands:
        p = items[j]
        if not send(dev, p):
            print("   Le Tiller s'est déconnecté pendant le rejeu, juste après :", hx(p))
            return dev, ("deconnexion", p)
        print(f"   {hx(p)}")
        t0 = time.perf_counter()
        while time.perf_counter() - t0 < 1.0:
            if " " in keys():
                found = j
                break
            time.sleep(0.02)
        if found is not None:
            break
    if found is None:
        print("   Rien vu au rejeu. Peut-être une combinaison de plusieurs commandes à la suite.")
        return dev, None
    # La coupable est la dernière envoyée ou celle d'avant (temps de réaction)
    for j in (found, found - 1, found - 2):
        if j < cands[0]:
            break
        dev = reset_led(dev)
        print(f"\nTest isolé : {hx(items[j])}")
        send(dev, items[j])
        time.sleep(0.8)
        if ask_yes_no("La LED a changé ?"):
            desc = input("Décris en quelques mots (couleur, clignote...) puis Entrée : ").strip()
            return dev, (items[j], desc)
    print("   Pas confirmé isolément : la réaction dépend peut-être de la commande précédente.")
    return dev, None


def main():
    ap = argparse.ArgumentParser()
    ap.add_argument("--long", action="store_true")
    ap.add_argument("--delai", type=float, default=25, help="ms entre deux commandes")
    a = ap.parse_args()
    delay = a.delai / 1000

    dev = open_dev()
    if not dev:
        sys.exit("Tiller introuvable.")
    print("Tiller ouvert. ESPACE = la LED change, q = quitter.\n")

    log_f = open(os.path.join(HERE, "tiller_fuzz_log.csv"), "w", newline="")
    log = csv.writer(log_f, delimiter=";")
    log.writerow(["time", "famille", "index", "payload", "envoi"])
    found_path = os.path.join(HERE, "tiller_led_found.csv")
    new_file = not os.path.exists(found_path)
    found_f = open(found_path, "a", newline="")
    found = csv.writer(found_f, delimiter=";")
    if new_file:
        found.writerow(["payload", "description"])

    try:
        for name, items in families(a.long):
            print(f"== {name} ({len(items)} commandes)")
            start = 0
            while True:
                status, i = run_fast(dev, name, items, start, delay, log)
                log_f.flush()
                if status == "done":
                    break
                if status == "quit":
                    return
                if status == "lost":
                    print(f"\n!! Le Tiller ne répond plus juste après : {hx(items[i])}")
                    print("   C'est intéressant (commande de reset ou de bootloader ?). Je la note.")
                    found.writerow([hx(items[i]), "DECONNEXION"])
                    found_f.flush()
                    dev = reset_led(dev)
                    start = i + 1
                    continue
                dev, res = find_culprit(dev, name, items, i, delay)
                if res:
                    found.writerow([hx(res[1]) if res[0] == "deconnexion" else hx(res[0]),
                                    res[0] if res[0] == "deconnexion" else res[1]])
                    found_f.flush()
                    print("   Noté dans tiller_led_found.csv")
                if not ask_yes_no("\nOn continue la recherche ?"):
                    return
                dev = reset_led(dev)
                start = i + 1
        print("\nRecherche terminée.")
    finally:
        log_f.close()
        found_f.close()
        try:
            dev.close()
        except Exception:
            pass
        print(f"Résultats : {found_path}")


if __name__ == "__main__":
    main()
