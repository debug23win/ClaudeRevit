"""Paired, read-only MCP category tasks. Python 3.11+, mcp 1.x. Launch only trusted servers."""
import argparse
import asyncio
import hashlib
import json
import math
import statistics
import time
import urllib.request
from contextlib import AsyncExitStack
from pathlib import Path

from mcp import ClientSession, StdioServerParameters
from mcp.client.stdio import stdio_client


def fingerprint(path):
    with path.open("rb") as source:
        return hashlib.file_digest(source, "sha256").hexdigest()


def read_count(result, path):
    if result.isError:
        raise ValueError("MCP tool failed")
    values = [result.structuredContent] + [x.text for x in result.content if x.type == "text"]
    for value in values:
        try:
            for key in path.split("."):
                if isinstance(value, str):
                    value = json.loads(value)
                value = value[key]
            if type(value) is int and value >= 0:
                return value
        except (ValueError, KeyError, TypeError):
            continue
    raise ValueError("Expected integer field " + path)


def choose(model, task, schema):
    # No tools or model data leave the machine. Accept only category selection.
    prompt = ("Choose the exact Revit category for the task. Return JSON with one key category. "
              + task + "\nRead-only tool schema: " + json.dumps(schema))
    body = json.dumps(dict(model=model, prompt=prompt, format="json", stream=False,
                           options=dict(seed=1, temperature=0))).encode()
    request = urllib.request.Request("http://127.0.0.1:11434/api/generate", data=body,
                                     headers={"Content-Type": "application/json"})
    with urllib.request.urlopen(request, timeout=120) as response:
        return json.loads(json.load(response)["response"])["category"]


async def verify(client, fixture, previous=None):
    args = dict(action="verify", fixture_path=str(fixture.resolve()))
    if previous:
        args["expected_revision"] = previous["health"]["revision"]
    async with asyncio.timeout(900):
        response = await client.call_tool("project_data", args)
    if response.isError:
        raise ValueError("Verify failed. Check active unmodified RVT and revision.")
    report = response.structuredContent or json.loads(response.content[0].text)
    if not report["consistent"] or (previous and report["session"] != previous["session"]):
        raise ValueError("Index mismatch or document switch")
    return report


async def run(cfg, output):
    fixture = Path(cfg["rvt"])
    digest = fingerprint(fixture)
    if digest != cfg["sha256"] or len(cfg["servers"]) < 2:
        raise ValueError("Check fixture SHA256 and server list")
    rounds = cfg.get("rounds", 5)
    if not 1 <= rounds <= 50 or not cfg["tasks"]:
        raise ValueError("Provide tasks and 1..50 rounds")
    model = cfg.get("ollama_model")
    if not cfg["tasks"] or any(type(task["expected"]) is not int or task["expected"] < 0 for task in cfg["tasks"]):
        raise ValueError("Each task requires an independent known count.")
    if Path(output).exists():
        raise FileExistsError(output)
    results = []
    async with AsyncExitStack() as stack:
        servers = []
        for name, spec in cfg["servers"].items():
            started = time.perf_counter()
            cmd, *args = spec["command"]
            io = await stack.enter_async_context(stdio_client(StdioServerParameters(command=cmd, args=args)))
            client = await stack.enter_async_context(ClientSession(*io))
            async with asyncio.timeout(60):
                info = await client.initialize()
                tools = await client.list_tools()
                catalog = list(tools.tools)
                while tools.nextCursor:
                    tools = await client.list_tools(cursor=tools.nextCursor)
                    catalog.extend(tools.tools)
            tool = next((t for t in catalog if t.name == spec["tool"]), None)
            if tool is None or tool.name not in ("filter_elements", "query_elements", "get_elements"):
                raise ValueError(f"Missing read-only adapter on {name}. Check profile.")
            servers.append((name, client, spec, tool, info.serverInfo.version, time.perf_counter()-started))
        verifier = next(c for name, c, *_ in servers if name == cfg["verify_server"])
        baseline = await verify(verifier, fixture)
        for n in range(rounds):
            for task in cfg["tasks"]:
                for name, client, spec, tool, version, startup in servers[n % len(servers):]+servers[:n % len(servers)]:
                    row = dict(server=name, version=version, round=n+1, category=task["category"],
                               startup_ms=round(startup*1000), expected=task["expected"], correct=False)
                    start = time.perf_counter()
                    try:
                        category = await asyncio.to_thread(choose, model, task["prompt"], tool.inputSchema) if model else task["category"]
                        if category != task["category"]:
                            raise ValueError("incorrect category")
                        args = dict(category=category, limit=1)
                        if tool.name == "query_elements":
                            args.update(actionSummary=task["prompt"], includeParameters=False)
                        before = time.perf_counter()
                        row["first_action_ms"] = round((before-start)*1000, 2)
                        async with asyncio.timeout(90):
                            response = await client.call_tool(tool.name, args)
                        row["tool_ms"] = round((time.perf_counter()-before)*1000, 2)
                        row["actual"] = read_count(response, spec["count"])
                        row["correct"] = row["actual"] == task["expected"]
                    except Exception as exc:
                        row["error"] = type(exc).__name__ + (": "+str(exc)[:120] if isinstance(exc, ValueError) else "")
                    row["elapsed_ms"] = round((time.perf_counter()-start)*1000, 2)
                    results.append(row)
        final = await verify(verifier, fixture, baseline)
    summary = {}
    for name in cfg["servers"]:
        rows = [r for r in results if r["server"] == name]
        times = sorted(r["elapsed_ms"] for r in rows if r["correct"])
        summary[name] = dict(correct=len(times), attempts=len(rows),
                             median_ms=statistics.median(times) if times else None,
                             p95_ms=times[math.ceil(.95*len(times))-1] if times else None)
    valid = fingerprint(fixture) == digest
    report = dict(before=baseline, after=final, fixture_sha256=digest, file_unchanged=valid, model=model, summary=summary, trials=results)
    with Path(output).open("x", encoding="utf-8") as dest:
        json.dump(report, dest, indent=2, ensure_ascii=False)
    print(json.dumps(summary))
    return valid and all(row["correct"] for row in results)


if __name__ == "__main__":
    parser = argparse.ArgumentParser()
    parser.add_argument("config", type=Path)
    parser.add_argument("output")
    options = parser.parse_args()
    raise SystemExit(0 if asyncio.run(run(json.loads(options.config.read_text(encoding="utf-8-sig")), options.output)) else 1)
