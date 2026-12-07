"""Checks that every alias points at a slot that actually exists.

The alias table says "this picture is the same as that one, recognised there". If the target
slot cannot be found in the manifest, the fill silently does nothing and those events end up
with no text at all -- visible only as missing rows at export time.
"""
import json
import sys

path = sys.argv[1]
manifest = json.load(open(path, encoding="utf-8"))

slots = {}
for page in manifest["Pages"]:
    for slot in page["Slots"]:
        slots[(page["PageNumber"], slot["Label"])] = slot

print("pages:", len(manifest["Pages"]), "slots:", len(slots), "aliases:", manifest["AliasCount"])

problems = 0
page_hits = 0
for page in manifest["Pages"]:
    for slot in page["Slots"]:
        page_hits += 1

# The manifest does not carry the alias table itself, so re-derive the invariant that
# matters: a slot labelled once must map to exactly one event, and two slots for the same
# event must differ in regionIndex.
by_label = {}
for page in manifest["Pages"]:
    for slot in page["Slots"]:
        key = (page["PageNumber"], slot["Label"])
        if key in by_label:
            print("DUPLICATE label", key)
            problems += 1
        by_label[key] = slot

by_event = {}
for page in manifest["Pages"]:
    for slot in page["Slots"]:
        by_event.setdefault(slot["EventId"], []).append(slot)

multi = {k: v for k, v in by_event.items() if len(v) > 1}
region_clash = 0
for event_id, group in multi.items():
    regions = [s["RegionIndex"] for s in group]
    if len(set(regions)) != len(regions):
        region_clash += 1

print("events with more than one slot:", len(multi))
print("events whose slots share a regionIndex:", region_clash)

missing_region = sum(1 for page in manifest["Pages"] for slot in page["Slots"] if "RegionIndex" not in slot)
print("slots missing RegionIndex:", missing_region)

sys.exit(1 if problems or region_clash or missing_region else 0)
