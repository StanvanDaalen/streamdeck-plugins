"""Builds the ready page the Sim Racing plugin brings along (manifest "Profiles"), for the Stream Deck + (8 keys, 4 dials).

Same format as F1/profiles/make_profiles.py. The fourth dial stays free for the wheel base.
Run: python SimRacing/profiles/make_profile.py   (writes SimRacing/sdPlugin/profiles/*.streamDeckProfile)
"""
import json
import os
import uuid
import zipfile

HERE = os.path.dirname(os.path.abspath(__file__))
SD = os.path.join(HERE, "..", "sdPlugin")
NS = uuid.UUID("b2d6c1f4-0c57-4c0e-9f0b-4b1e5f7a9c21")  # stable ids: the same file every build
FILE, NAME, MODEL = "Sim Racing Plus", "Sim Racing", "20GBD9901"
KEYS = {"0,0": "fuel", "1,0": "tyres", "2,0": "position", "3,0": "flag", "0,1": "limiter", "1,1": "pit", "2,1": "laps", "3,1": "button"}
DIALS = {"0,0": "brake", "1,0": "aids", "2,0": "bars"}


def sid(*parts):
    return str(uuid.uuid5(NS, "/".join(parts)))


def main():
    with open(os.path.join(SD, "manifest.json"), encoding="utf-8") as f:
        manifest = json.load(f)
    names = {a["UUID"].split(".")[-1]: a["Name"] for a in manifest["Actions"]}

    def action(pos, act):
        return {"ActionID": sid(pos, act), "LinkedTitle": True, "Name": names[act],
                "Plugin": {"Name": manifest["Name"], "UUID": manifest["UUID"], "Version": manifest["Version"]},
                "Resources": None, "Settings": {}, "State": 0, "States": [{}], "UUID": "com.stan.simracing." + act}

    page, default = sid("page"), sid("default")
    root = sid("profile").upper() + ".sdProfile/"
    top = {"Device": {"Model": MODEL, "UUID": ""}, "Name": NAME, "Pages": {"Current": page, "Default": default, "Pages": [page]}, "Version": "3.0"}
    full = [{"Actions": {p: action(p, a) for p, a in KEYS.items()}, "Type": "Keypad"}, {"Actions": {p: action("d" + p, a) for p, a in DIALS.items()}, "Type": "Encoder"}]
    empty = [{"Actions": None, "Type": "Keypad"}, {"Actions": None, "Type": "Encoder"}]
    os.makedirs(os.path.join(SD, "profiles"), exist_ok=True)
    with zipfile.ZipFile(os.path.join(SD, "profiles", FILE + ".streamDeckProfile"), "w", zipfile.ZIP_DEFLATED) as z:
        z.writestr(root + "manifest.json", json.dumps(top, separators=(",", ":")))
        for id_, controllers in ((page, full), (default, empty)):
            z.writestr(root + "Profiles/" + id_.upper() + "/manifest.json", json.dumps({"Controllers": controllers, "Icon": "", "Name": ""}, separators=(",", ":")))


if __name__ == "__main__":
    main()
