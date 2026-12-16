"""Live desktop test. Run on a stationary scene. Temporarily shows the HUD."""
import json
import urllib.request
from uuid import uuid4


def request(method, params):
    data = json.dumps(dict(jsonrpc="2.0", id=1, method=method, params=params)).encode()
    req = urllib.request.Request("http://127.0.0.1:9837/mcp", data=data,
                                 headers={"Content-Type": "application/json",
                                          "Accept": "application/json, text/event-stream"})
    with urllib.request.urlopen(req, timeout=45) as response:
        return json.load(response)["result"]


def call(name, expect_error=False, **args):
    result = request("tools/call", dict(name=name, arguments=args))
    content = result["content"]
    assert result["isError"] is expect_error, content[0]["text"]
    if expect_error:
        return
    if args.get("return_image"):
        assert content[1]["type"] == "image" and content[1]["mimeType"] == "image/png"
    return json.loads(content[0]["text"])


def check_pose(before):
    after = call("get_camera")
    for key in ("position", "rotation"):
        for a, b in zip(before[key], after[key]):
            delta = a - b
            if key == "rotation":
                delta = (delta + 180) % 360 - 180
            assert abs(delta) < 0.0001, (key, before, after)
    assert abs(before["fov"] - after["fov"]) < 0.0001


def test_visibility():
    tools = {t["name"]: t for t in request("tools/list", {})["tools"]}
    assert "get_ui_state" in tools
    assert "visible" in tools["set_ui_visibility"]["inputSchema"]["required"]
    assert "hide_ui" in tools["capture_view"]["inputSchema"]["properties"]
    before = call("get_ui_state")
    assert before["available"] and not before["loading"] and not before["world_ui_active"]
    camera = call("get_camera")
    path = "Saves/PluginData/vam-mcp/ui-smoke-" + uuid4().hex + ".png"
    print("Temporary capture:", path)
    remembered = before["hud_visible"] if before["visible"] else None
    try:
        if remembered is None:
            remembered = call("set_ui_visibility", visible=True)["hud_visible"]
        for visible, hud in [(True, True), (True, False), (False, False)]:
            for _ in range(2):
                state = call("set_ui_visibility", visible=visible, hud_visible=hud)
                assert state["visible"] is visible and state["hud_visible"] is hud
            call("capture_view", width=320, height=200, path=path, hide_ui=True, return_image=True)
            assert call("get_ui_state") == state
            check_pose(camera)
        for args in [{}, {"visible": "wrong"}, {"visible": False, "hud_visible": True}]:
            call("set_ui_visibility", expect_error=True, **args)
        call("capture_view", expect_error=True, hide_ui="wrong", path=path)
        assert call("get_ui_state") == state
    finally:
        if remembered is not None:
            call("set_ui_visibility", visible=True, hud_visible=remembered)
        if not before["visible"]:
            call("set_ui_visibility", visible=False)
    assert call("get_ui_state") == before
    check_pose(camera)
    print("UI and camera checks passed.")


if __name__ == "__main__":
    test_visibility()
