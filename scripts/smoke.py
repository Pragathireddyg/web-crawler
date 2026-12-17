"""Check the running Compose stack through the same nginx proxy as the browser."""
import json
import os
import time
from urllib.request import Request, urlopen

BASE = "http://127.0.0.1:" + os.getenv("WEB_PORT", "3000")


def request(path, data=None):
    body = json.dumps(data).encode() if data is not None else None
    req = Request(BASE + path, body, {"Content-Type": "application/json"})
    with urlopen(req, timeout=10) as response:
        return json.load(response)


def pages(node):
    yield node
    for child in node["children"]:
        yield from pages(child)


def main():
    # Omit maxDepth to exercise the API's default.
    job = request("/api/jobs", {"url": "https://sample.crawler.test/"})
    path = "/api/jobs/" + job["jobId"]
    deadline = time.monotonic() + 45
    while True:
        result = request(path)
        if result["status"] not in ("Running", "Pending"):
            break
        if time.monotonic() > deadline:
            raise TimeoutError(result)
        time.sleep(0.3)

    assert result["status"] == "Completed" and result["maxDepth"] == 2, result
    progress = result["progress"]
    assert [progress[k] for k in ("completed", "failed", "skipped", "queued")] == [6, 1, 1, 0], result
    root = request(path + "/tree")
    nodes = list(pages(root))
    assert len(nodes) == len({p["url"] for p in nodes}) == 8, nodes
    assert max(p["depth"] for p in nodes) == 2
    assert root["domainLinkRatio"] == 0.8
    links = request(f"{path}/pages/{root['pageId']}/links")
    assert len(links) == 5 and sum(link["isInternal"] for link in links) == 4
    print("Sample crawl passed", job["jobId"], progress)


if __name__ == "__main__":
    main()
