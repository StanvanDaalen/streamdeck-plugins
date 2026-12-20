"""Builds the Streams profile for the Stream Deck + that the plugin brings along (manifest "Profiles").

Three pages (a swipe goes to the next one) of four stream dials with a key for each above it, and Back, mute, pause and
to live for all streams in the upper row, in Stream Deck's own profile format
(version 3.0), like F1/profiles/make_profiles.py. The plugin switches to it itself.

Run: python VolumeLauncher/profiles/make_profiles.py
"""
import json
import os
import uuid
import zipfile

HERE = os.path.dirname(os.path.abspath(__file__))
OUT = os.path.join(HERE, "..", "sdPlugin", "profiles")
NS = uuid.UUID("0c0ea5f4-6a0e-4a5c-9c1b-8f4b0d1f7e21")  # stable ids: the same file every build
NAME, PAGES = "Streams Plus", 3


def sid(*parts):
    return str(uuid.uuid5(NS, "/".join(parts)))


def action(where, act, name, settings, version):
    return {
        "ActionID": sid(where), "LinkedTitle": True, "Name": name,
        "Plugin": {"Name": "Volume & Launcher", "UUID": "com.stan.gamevolume", "Version": version}, "Resources": None,
        "Settings": settings, "State": 0, "States": [{}], "UUID": "com.stan.gamevolume." + act,
    }


def build(version):
    os.makedirs(OUT, exist_ok=True)
    pages, default = [sid("page", str(n)) for n in range(PAGES)], sid("default")
    root = sid("profile").upper() + ".sdProfile/"
    files = {"manifest.json": {
        "Device": {"Model": "20GBD9901", "UUID": ""}, "Name": "Streams",
        "Pages": {"Current": pages[0], "Default": default, "Pages": pages}, "Version": "3.0"}}
    for n, page in enumerate(pages):
        keys = {"0,0": action(f"{n}/back", "streamback", "Back", {}, version)}
        for i, what in enumerate(("mute", "pause", "live"), 1):
            keys[f"{i},0"] = action(f"{n}/{what}", "streamall", "All Streams", {"do": what}, version)
        for i in range(4):
            keys[f"{i},1"] = action(f"{n}/key{i}", "streamkey", "Only This Stream", {"page": n}, version)
        dials = {f"{i},0": action(f"{n}/{i}", "stream", "Stream", {"page": n}, version) for i in range(4)}
        files[f"Profiles/{page.upper()}/manifest.json"] = {
            "Controllers": [{"Actions": keys, "Type": "Keypad"}, {"Actions": dials, "Type": "Encoder"}], "Icon": "", "Name": ""}
    files[f"Profiles/{default.upper()}/manifest.json"] = {
        "Controllers": [{"Actions": None, "Type": "Keypad"}, {"Actions": None, "Type": "Encoder"}], "Icon": "", "Name": ""}
    with zipfile.ZipFile(os.path.join(OUT, NAME + ".streamDeckProfile"), "w", zipfile.ZIP_DEFLATED) as z:
        for path, data in files.items():
            z.writestr(zipfile.ZipInfo(root + path, (2026, 1, 1, 0, 0, 0)), json.dumps(data, separators=(",", ":")), zipfile.ZIP_DEFLATED)


if __name__ == "__main__":
    with open(os.path.join(HERE, "..", "sdPlugin", "manifest.json"), encoding="utf-8-sig") as f:
        build(json.load(f)["Version"])
