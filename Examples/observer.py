#!/usr/bin/env python3
"""Наблюдатель. Один запрос на отправку свежей отметки за эпизод."""

import json
import sys


def decide(view, memory):
    if memory == "1":
        return [], "Донесение уже запрошено", memory

    brief = view["Brief"]
    address = brief["Superior"]
    instruction = brief["Directive"] or brief["Charter"]
    text = instruction["Text"].strip()
    if text.casefold() == "жди":
        return [], "Жду по инструкции", memory
    if text.casefold().startswith("доложи "):
        address = text.split(maxsplit=1)[1]
    if not any(a["CanSend"] and a["Address"] == address for a in view["Addresses"]):
        return [], "Нет доступного адресата", memory

    marks = [view["Contact"]] + [s["LastContact"] for s in view["Streams"]]
    newest = max((m for m in marks if m), key=lambda m: m["SampleUs"], default=None)
    if not newest or view["NowUs"] - newest["SampleUs"] >= view["Assignment"]["MaxAgeUs"]:
        return [], "Жду свежую отметку", memory
    report = {"Address": address, "Text": "Есть наблюдение", "Forwarded": newest}
    return [{"Send": report}], "Передать наблюдение", "1"


for line in sys.stdin.buffer:
    request = json.loads(line)
    if "Protocol" in request:
        response = dict(Protocol=1, Role="Observer", Id="observer", Version="1",
                        AcceptsText=True, InitialMemory="0")
    elif "Restore" in request:
        response = {"Ready": request["Restore"] in ("0", "1")}
    else:
        actions, reason, state = decide(request["Input"], request["Memory"])
        response = {"Id": request["Id"], "Reply": {
            "Actions": actions, "Reason": reason, "Memory": state}}
    print(json.dumps(response), flush=True)
