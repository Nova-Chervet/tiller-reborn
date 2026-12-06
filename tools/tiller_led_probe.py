"""
tiller_led_probe.py - Cherche comment piloter la LED du Tiller.

Utilisation :
    py tiller_led_probe.py

Le script :
  1. affiche les infos HID et, si possible, le "report descriptor" (la carte
     officielle des rapports que le Tiller accepte) ;
  2. essaie une série de commandes, une par une, par plusieurs méthodes ;
  3. après chaque essai, te demande ce que fait la LED :
        o = la LED a changé (allumée, couleur, clignote...)
        Entrée = rien
        q = arrêter
Tout est enregistré dans tiller_led_results.csv (y compris les erreurs Windows).
"""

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
    msvcrt = None

VID, PID = 0x16D0, 0x0DE0
HERE = os.path.dirname(os.path.abspath(__file__))
OUT_LEN = 8  # taille de l'endpoint OUT d'après les descripteurs USB


def hx(data):
    return " ".join(f"{b:02x}" for b in data)


def open_dev():
    devs = hid.enumerate(VID, PID)
    if not devs:
        sys.exit("Tiller introuvable.")
    for d in devs:
        print("Interface :", {k: d.get(k) for k in ("interface_number", "usage_page", "usage", "product_string")})
    dev = hid.device()
    dev.open_path(devs[0]["path"])
    dev.set_nonblocking(True)
    return dev


def dump_descriptor(dev):
    fn = getattr(dev, "get_report_descriptor", None)
    if not fn:
        print("(Cette version de hidapi ne sait pas lire le report descriptor : "
              "py -m pip install -U hidapi pour l'avoir)")
        return None
    try:
        desc = fn()
        print(f"Report descriptor ({len(desc)} octets) :\n{hx(desc)}\n")
        return desc
    except Exception as e:
        print("Lecture du report descriptor impossible :", e)
        return None


def last_report(dev):
    """Vide le tampon et renvoie le rapport le plus récent."""
    last = None
    for _ in range(200):
        r = dev.read(64)
        if not r:
            break
        last = r
    time.sleep(0.05)
    r = dev.read(64)
    return r or last


def err(dev):
    try:
        return dev.error() or ""
    except Exception:
        return ""


def do_write(dev, rid, payload):
    try:
        n = dev.write([rid] + payload)
    except Exception as e:
        return f"exception: {e}"
    return f"{n}" + (f" ({err(dev)})" if n < 0 else "")


def do_feature(dev, rid, payload):
    try:
        n = dev.send_feature_report([rid] + payload)
    except Exception as e:
        return f"exception: {e}"
    return f"{n}" + (f" ({err(dev)})" if n < 0 else "")


def build_tests():
    tests = []
    # 1) Un seul octet à ff, les autres à 0 -> trouve quel octet compte
    for i in range(OUT_LEN):
        p = [0] * OUT_LEN
        p[i] = 0xFF
        tests.append((f"octet {i} = ff", p))
    tests.append(("tout à ff", [0xFF] * OUT_LEN))
    tests.append(("tout à 01", [0x01] * OUT_LEN))
    # 2) Premier octet = numéro de commande, reste à ff (luminosité/couleur max)
    for c in range(1, 17):
        tests.append((f"commande {c:02x} + ff", [c] + [0xFF] * (OUT_LEN - 1)))
    # 3) Ce que le Tiller renvoie déjà dans ses octets 7-8 (40 18)
    tests.append(("40 18 en tête", [0x40, 0x18] + [0] * (OUT_LEN - 2)))
    return tests


def ask():
    print("   LED changée ? [o]ui / [Entrée] rien / [q]uitter : ", end="", flush=True)
    if msvcrt:
        while True:
            k = msvcrt.getwch().lower()
            if k in ("o", "\r", "q", "n"):
                print(k if k != "\r" else "rien")
                return {"o": "OUI", "q": "QUIT"}.get(k, "rien")
    k = input().strip().lower()
    return {"o": "OUI", "q": "QUIT"}.get(k, "rien")


def main():
    dev = open_dev()
    dump_descriptor(dev)
    before = last_report(dev)
    print("Rapport au repos :", hx(before) if before else "(aucun)")

    methods = [
        ("write id0", lambda p: do_write(dev, 0, p)),
        ("write id1", lambda p: do_write(dev, 1, p[:OUT_LEN - 1])),
        ("feature id0", lambda p: do_feature(dev, 0, p)),
    ]

    path = os.path.join(HERE, "tiller_led_results.csv")
    with open(path, "w", newline="") as f:
        w = csv.writer(f, delimiter=";")
        w.writerow(["methode", "test", "payload", "retour", "rapport_apres", "led"])
        for mname, send in methods:
            print(f"\n===== Méthode : {mname} =====")
            # test rapide : si la méthode échoue d'emblée, on le note et on passe
            for label, payload in build_tests():
                send([0] * OUT_LEN)  # remise à zéro
                time.sleep(0.3)
                ret = send(payload)
                time.sleep(0.4)
                after = last_report(dev)
                print(f"[{mname}] {label:<18} {hx(payload)}  -> retour {ret}"
                      f"  | rapport : {hx(after) if after else '-'}")
                if ret.startswith("-1") or ret.startswith("exception"):
                    w.writerow([mname, label, hx(payload), ret, hx(after) if after else "", "erreur"])
                    f.flush()
                    print("   Échec d'envoi, méthode abandonnée.")
                    break
                ans = ask()
                w.writerow([mname, label, hx(payload), ret, hx(after) if after else "", ans])
                f.flush()
                if ans == "QUIT":
                    print(f"\nArrêt. Résultats : {path}")
                    return
                if ans == "OUI":
                    print("   Noté ! On continue pour voir les autres effets.")
    send = None
    dev.close()
    print(f"\nTerminé. Résultats : {path}")


if __name__ == "__main__":
    main()
