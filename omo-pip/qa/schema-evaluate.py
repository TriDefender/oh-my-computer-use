#!/usr/bin/env python3
"""Offline JSON-schema evaluation of the omo-pip MCP bridge's REAL tool schemas.

Nothing here touches a host, a pipe, a desktop, an OpenCode importer or any
user configuration. The inputs are two files mcp-boundary-test.exe wrote from
the bridge's own tools/list and tools/call:

  tools.json  the `result` of tools/list (name, description, inputSchema per tool)
  cases.json  [{tool, args, isError, code, forwarded}] what the real bridge
              answered for each payload

and this script evaluates every schema with a real validator (jsonschema, two
drafts) and compares:

  1. a hand-declared table of shapes that MUST be rejected / accepted by the
     published schema of each input tool;
  2. every runtime refusal with an argument or mode code MUST also be a schema
     refusal (the client-side check may never be weaker than the bridge);
  3. a runtime `unsupported` answer is tolerated for ONE reason only (a
     bridge build without a Human executor): the schema accepts the payload
     because its arguments are valid, and the runtime refuses it. This
     build has none: every schema-valid human call is forwarded like a
     fast one. Schema acceptance is a validation statement, not a promise
     that the action runs;
  4. every admitted call (isError false) MUST be accepted by the schema and
     forwarded to the host.

Exit code 0 = every check passed.

  python qa\\schema-evaluate.py <dump-dir>
"""
import importlib.metadata
import json
import sys

try:
    import jsonschema
    from jsonschema import Draft7Validator, Draft202012Validator
except ImportError as exc:  # pragma: no cover - environment problem
    print("FAIL jsonschema is not installed: " + str(exc))
    sys.exit(2)

INPUT_TOOLS = ["cua_click", "cua_move", "cua_type", "cua_key", "cua_drag", "cua_scroll"]
OBSERVATION_TOOLS = ["cua_status", "cua_windows", "cua_tree", "cua_window_shot", "cua_screenshot", "cua_element_at", "cua_wait_for", "cua_up", "cua_down"]
TARGETING = ["startX", "startY", "endX", "endY", "x", "y", "hwnd", "shotWidth", "shotHeight"]
POINTER_TOOLS = ("cua_click", "cua_move", "cua_drag", "cua_scroll")

failed = 0
passed = 0


def check(name, ok, detail=""):
    global failed, passed
    if ok:
        passed += 1
    else:
        failed += 1
        print("FAIL " + name + ((" :: " + detail) if detail else ""))


def validators(schema):
    return [Draft7Validator(schema), Draft202012Validator(schema)]


def errors_for(schema, args):
    """Errors from both drafts; empty only when both drafts accept."""
    out = []
    for validator in validators(schema):
        for error in sorted(validator.iter_errors(args), key=lambda e: list(e.path)):
            out.append(error.message[:160])
    return out


def human(tool, **extra):
    args = {"mode": "human", "lease": "L"}
    if tool == "cua_move":
        args.update(dx=10, dy=-3)
    elif tool == "cua_drag":
        args.update(dx=120, dy=-40)
    elif tool == "cua_type":
        args["text"] = "hi"
    elif tool == "cua_key":
        args["vk"] = 13
    args.update(extra)
    return args


def fast(tool, **extra):
    args = {"lease": "L"}
    if tool in ("cua_click", "cua_move"):
        args.update(x=5, y=6)
    elif tool == "cua_drag":
        args.update(startX=1, startY=2, endX=3, endY=4)
    elif tool == "cua_type":
        args["text"] = "hi"
    elif tool == "cua_key":
        args["vk"] = 13
    elif tool == "cua_scroll":
        args.update(x=5, y=6, delta=-120)
    args.update(extra)
    return args


def one_of_exactly_one(schema, args):
    """True when exactly one oneOf branch accepts `args` (what oneOf means)."""
    branches = schema.get("oneOf", [])
    accepting = sum(1 for branch in branches if not errors_for(branch, args))
    return accepting == 1


PLAIN_CALL = {"cua_tree": {"hwnd": 9, "title": "t", "depth": 3}, "cua_window_shot": {"hwnd": 9, "title": "t"},
              "cua_element_at": {"x": 0, "y": 0}, "cua_wait_for": {"kind": "window", "title": "T"}}


def declared_table(schemas):
    for tool in INPUT_TOOLS:
        schema = schemas[tool]["inputSchema"]
        must_accept = [
            ("fast, mode omitted", fast(tool)),
            ("explicit fast", fast(tool, mode="fast")),
            ("human, valid arguments", human(tool)),
        ]
        if tool == "cua_click":
            must_accept.append(("legacy fast click by hwnd/shot size", fast(tool, hwnd=123, shotWidth=800, shotHeight=600, button="right")))
        if tool == "cua_click":
            must_accept.append(("fast click without lease", {"x": 1, "y": 2}))
        if tool == "cua_scroll":
            must_accept.append(("legacy fast scroll with delta only", {"delta": -120}))
        if tool == "cua_drag":
            must_accept.append(("fast drag with durationMs at both bounds", fast(tool, durationMs=100)))
            must_accept.append(("fast drag with durationMs 3000", fast(tool, durationMs=3000)))
        if tool == "cua_key":
            must_accept.append(("fast key with boolean modifiers", fast(tool, ctrl=True, alt=False, shift=None, win=None)))
        must_reject = []
        for key in TARGETING:
            must_reject.append(("human with " + key, human(tool, **{key: 1})))
            must_reject.append(("human with " + key + "=null", human(tool, **{key: None})))
        if tool in POINTER_TOOLS:
            for key in ("dx", "dy"):
                must_reject.append(("fast with " + key, fast(tool, **{key: 3})))
                must_reject.append(("fast (explicit) with " + key, fast(tool, mode="fast", **{key: 3})))
        if tool in ("cua_click", "cua_move"):
            bare = {"lease": "L"}
            must_reject.append(("fast without x,y", dict(bare)))
            must_reject.append(("fast without x,y, explicit", dict(bare, mode="fast")))
            must_reject.append(("fast with y=null", dict(bare, x=1, y=None)))
        if tool == "cua_drag":
            must_reject.append(("fast without endX", {"lease": "L", "startX": 1, "startY": 2, "endY": 4}))
            must_reject.append(("fast with startY=null", {"lease": "L", "startX": 1, "startY": None, "endX": 3, "endY": 4}))
        if tool == "cua_key":
            must_reject.append(("fast without vk", {"lease": "L"}))
        if tool == "cua_type":
            must_reject.append(("fast without text", {"lease": "L"}))
        # Bounds: every numeric property is an integer with explicit minimum/maximum.
        int32 = {"minimum": -2147483648, "maximum": 2147483647}
        bounds = {k: dict(int32) for k in ("x", "y", "dx", "dy", "startX", "startY", "endX", "endY", "shotWidth", "shotHeight")}
        bounds["delta"] = {"minimum": -32768, "maximum": 32767}
        bounds["hwnd"] = {"minimum": 1, "maximum": 9223372036854775807}
        bounds["durationMs"] = {"minimum": 100, "maximum": 3000}
        bounds["vk"] = {"minimum": 1, "maximum": 254}
        props = schema.get("properties", {})
        for key, limit in bounds.items():
            if key in props:
                prop = props[key]
                # Optional fields also admit null (the runtime reads null as "not supplied"); bounds apply to a supplied number.
                types = prop.get("type")
                types = types if isinstance(types, list) else [types]
                check(tool + " schema property " + key + " is an integer with bounds " + str(limit) + (" (nullable)" if None in types or "null" in types else ""),
                      "integer" in types and prop.get("minimum") == limit["minimum"] and prop.get("maximum") == limit["maximum"],
                      json.dumps(prop, sort_keys=True))
        if "button" in props:
            allowed = {"cua_click": ["left", "middle", "right"], "cua_drag": ["left"]}[tool]
            check(tool + " schema property button allows only " + str(allowed) + " (and null)", sorted(str(v) for v in props["button"].get("enum", [])) == sorted(str(v) for v in allowed + [None]), json.dumps(props["button"]))
        for mod in ("ctrl", "alt", "shift", "win"):
            if mod in props:
                check(tool + " schema property " + mod + " is boolean or null", props[mod].get("type") == ["boolean", "null"], json.dumps(props[mod]))
        if "text" in props:
            check(tool + " schema property text is a string", props["text"].get("type") == "string")
        numeric = {
            "cua_click": (fast(tool), ("x", "y", "hwnd", "shotWidth", "shotHeight")),
            "cua_move": (fast(tool), ("x", "y")),
            "cua_drag": ({"mode": "human", "lease": "L", "dx": 1, "dy": 2}, ("dx", "dy")),
            "cua_scroll": (fast(tool), ("x", "y", "delta")),
            "cua_key": (fast(tool), ("vk",)),
        }
        if tool in numeric:
            base, keys = numeric[tool]
            for key in keys:
                for label, value in (("NaN", float("nan")), ("+Infinity", float("inf")), ("-Infinity", float("-inf"))):
                    must_reject.append((key + " = " + label, dict(base, **{key: value})))
                for key2 in keys:
                    limit = bounds[key2]
                    edges = [("min", limit["minimum"]), ("max", limit["maximum"])]
                    for label, value in edges:
                        must_accept.append((key2 + " at " + label, dict(base, **{key2: value})))
                    bad_values = [("min-1", limit["minimum"] - 1), ("max+1", limit["maximum"] + 1), ("true", True), ("false", False),
                                  ("0.5", 0.5), ("string", "5"), ("1.0001", 1.0001)]
                    for label, value in bad_values:
                        must_reject.append((key2 + " = " + label, dict(base, **{key2: value})))
        if tool == "cua_drag":
            must_reject.append(("fast drag durationMs 99", fast(tool, durationMs=99)))
            must_reject.append(("fast drag durationMs \"400\"", fast(tool, durationMs="400")))
            must_reject.append(("fast drag button right", fast(tool, button="right")))
        if tool == "cua_click":
            must_reject.append(("fast click button \"Left\"", fast(tool, button="Left")))
        if tool == "cua_key":
            must_reject.append(("fast key ctrl \"true\"", fast(tool, ctrl="true")))
        if tool == "cua_type":
            must_reject.append(("fast type text 5", fast(tool, text=5)))
        must_reject.append(("unknown mode", dict(fast(tool), mode="turbo")))
        must_reject.append(("mode of the wrong type", dict(fast(tool), mode=1)))
        must_reject.append(("mode null", dict(fast(tool), mode=None)))
        for label, args in must_accept:
            errs = errors_for(schema, args)
            check("schema accepts " + tool + " " + label + " " + json.dumps(args, sort_keys=True), not errs and one_of_exactly_one(schema, args), " | ".join(errs))
        for label, args in must_reject:
            errs = errors_for(schema, args)
            check("schema rejects " + tool + " " + label + " " + json.dumps(args, sort_keys=True), bool(errs), "accepted by both drafts")
    for tool in OBSERVATION_TOOLS:
        schema = schemas[tool]["inputSchema"]
        check("schema of " + tool + " has no mode property", "mode" not in schema.get("properties", {}))
        check("schema of " + tool + " refuses a mode (not required mode), like the bridge", "mode" in schema.get("not", {}).get("required", []))
        check("schema of " + tool + " still accepts its plain call", not errors_for(schema, PLAIN_CALL.get(tool, {})))


MODE_NOTE = ("Mode is per action. Omitted means fast. Human uses relative motion, the current child pointer, and interruptible paced keyboard input. "
             "All input uses the versioned envelope. Unsupported hosts refuse rather than falling back; do not automatically retry.")


def descriptions(schemas):
    for tool in INPUT_TOOLS:
        text = schemas[tool]["description"]
        # The per-action mode note of record (mode-contract.cs ModeNote): every input description ends with it, word for word.
        check(tool + " description ends with the exact mode note", text.endswith(" " + MODE_NOTE), text[-120:])
        check(tool + " description says a valid human action is forwarded, not refused by the bridge", "sends nothing" not in text.lower() and "is unsupported" not in text.lower())
        check(tool + " description says omitted mode is fast", "Mode is per action. Omitted means fast." in text and "omitted mode is fast" not in text)
        check(tool + " description does not describe human motion as available", "real cursor" not in text and "dx/dy from" not in text)
    for tool in OBSERVATION_TOOLS:
        text = schemas[tool]["description"]
        check(tool + " description carries no per-action mode note", MODE_NOTE not in text)
        if tool == "cua_status":
            check("cua_status description names humanMode as the executor-support field", "humanMode identifies executor support" in text)
        else:
            check(tool + " description does not mention human input at all", "human" not in text.lower())


# Keys whose presence the LEGACY schema demands but the mode contract leaves to
# the host: the lease (the gate refuses a missing one) and the fast scroll delta
# (the host's documented default is 120). The schema is allowed to be stricter
# there; it is never allowed to be weaker.
HOST_OR_SCHEMA_OWNED = {"cua_drag": ["lease"], "cua_scroll": ["delta"]}


def runtime_cases(schemas, cases):
    weaker = 0
    unsupported = 0
    invalid = 0
    admitted = 0
    human_cases = 0
    human_forwarded = 0
    admitted_schema_refused = 0
    tolerated = {}
    compared = 0
    for case in cases:
        tool = case["tool"]
        args = case["args"]
        code = case.get("code")
        forwarded = case.get("forwarded")
        errors = errors_for(schemas[tool]["inputSchema"], args)
        schema_ok = not errors
        compared += 1
        # A schema-valid human payload: the bridge must forward it exactly like a fast one.
        human_valid = tool in INPUT_TOOLS and args.get("mode") == "human" and schema_ok
        human_cases += 1 if human_valid else 0
        if forwarded:
            # Admitted by the runtime: it must be accepted by the schema too.
            admitted += 1
            human_forwarded += 1 if human_valid else 0
            if not schema_ok:
                owned = [k for k in HOST_OR_SCHEMA_OWNED.get(tool, []) if k not in args]
                if owned:
                    tolerated[tool + ":" + owned[0]] = tolerated.get(tool + ":" + owned[0], 0) + 1
                else:
                    admitted_schema_refused += 1
                    print("   admitted but the schema refuses: " + tool + " " + json.dumps(args, sort_keys=True) + " -> " + " | ".join(errors[:2]))
        else:
            if code == "unsupported":
                unsupported += 1
                if tool not in INPUT_TOOLS or args.get("mode") != "human":
                    print("   unsupported on a non-human call: " + tool + " " + json.dumps(args, sort_keys=True))
                    weaker += 1
                if not schema_ok:
                    print("   unsupported but the schema refuses the arguments: " + tool + " " + json.dumps(args, sort_keys=True))
                    weaker += 1
            elif code in ("invalid_mode", "invalid_mode_arguments"):
                invalid += 1
                if schema_ok:
                    weaker += 1
                    print("   WEAKER SCHEMA: runtime refuses but the schema accepts " + tool + " " + json.dumps(args, sort_keys=True))
            else:
                print("   unexpected runtime answer (not forwarded, no mode code) " + str(code) + ": " + tool + " " + json.dumps(args, sort_keys=True))
                weaker += 1
    check("runtime verdicts compared: " + str(compared), compared >= 400, "only " + str(compared))
    check("every runtime refusal (invalid_mode, invalid_mode_arguments) is also a schema refusal and was never forwarded", weaker == 0, str(weaker) + " disagreement(s)")
    # The bridge validates and forwards a valid human call; "unsupported" is a host answer, never the bridge's. Zero here.
    check("no valid human call is answered unsupported by the bridge (it is forwarded to the host)", unsupported == 0, str(unsupported))
    check("every schema-valid human call was forwarded to the host (the bridge does not judge support itself)", human_forwarded >= 60 and human_forwarded == human_cases, str(human_forwarded) + "/" + str(human_cases))
    check("every admitted call was forwarded to the host (forwarded + unsupported + malformed = compared)", admitted + unsupported + invalid == compared, str(compared - admitted - unsupported - invalid) + " unaccounted")
    check("every admitted call is accepted by the schema", admitted_schema_refused == 0, str(admitted_schema_refused))
    print("   schema-only refusals (legacy schema stricter than the contract, by design): " + (", ".join(k + " x" + str(v) for k, v in sorted(tolerated.items())) or "none"))


def main():
    if len(sys.argv) != 2:
        print(__doc__)
        return 2
    dump = sys.argv[1].rstrip("\\/")
    with open(dump + "/tools.json", encoding="utf-8") as handle:
        tools = json.load(handle)
    with open(dump + "/cases.json", encoding="utf-8") as handle:
        cases = json.load(handle)
    schemas = {tool["name"]: tool for tool in tools["tools"]}
    check("tools/list has the expected session and lifecycle tools", sorted(schemas) == sorted(INPUT_TOOLS + OBSERVATION_TOOLS), ", ".join(sorted(schemas)))
    for tool in INPUT_TOOLS:
        schema = schemas[tool]["inputSchema"]
        check(tool + " schema is valid JSON Schema", Draft202012Validator.check_schema(schema) is None)
        branches = schema.get("oneOf", [])
        enums = []
        for branch in branches:
            mode = branch.get("properties", {}).get("mode", {})
            enums.append(mode.get("enum"))
        check(tool + " schema is oneOf of exactly a fast and a human branch", len(branches) == 2 and enums == [["fast"], ["human"]], json.dumps(enums))
        check(tool + " human branch requires mode", "mode" in branches[1].get("required", []))
        check(tool + " fast branch does not require mode", "mode" not in branches[0].get("required", []))
    for tool in OBSERVATION_TOOLS:
        check(tool + " schema is valid JSON Schema", Draft202012Validator.check_schema(schemas[tool]["inputSchema"]) is None)
    descriptions(schemas)
    declared_table(schemas)
    runtime_cases(schemas, cases)
    print("schema acceptance of a human payload is validation only: the bridge validates and forwards it in the envelope; the host owns the executor and its answer")
    print("jsonschema " + importlib.metadata.version("jsonschema") + ", drafts 7 and 2020-12")
    print(str(passed) + " passed, " + str(failed) + " failed")
    return 0 if failed == 0 else 1


if __name__ == "__main__":
    sys.exit(main())
