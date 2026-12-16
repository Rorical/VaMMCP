"""Live test. Run locally on a stationary, fully loaded desktop scene."""
import json
import runpy
import tempfile
from concurrent.futures import ThreadPoolExecutor
from pathlib import Path

ui = runpy.run_path(str(Path(__file__).with_name("test-ui.py")))
call, check_pose = ui["call"], ui["check_pose"]


def test_save():
    state, camera = call("get_ui_state"), call("get_camera")
    assert not state["loading"] and not state["world_ui_active"]
    assert state["select_mode"] == "Off"
    root = Path(call("status")["vaMRoot"]).resolve()
    with tempfile.TemporaryDirectory(prefix="mcp-test-", dir=root / "Saves/scene") as tmp:
        folder = Path(tmp)
        path = folder.relative_to(root).as_posix() + "/test"
        scene, icon = folder / "test.json", folder / "test.jpg"
        for _ in range(2):
            result = call("save_scene", path=path)
            assert result == {"saved": path + ".json", "thumbnail": path + ".jpg"}
            assert len(json.loads(scene.read_text(encoding="utf-8-sig"))["atoms"]) == call("list_atoms")["count"]
            data = icon.read_bytes()
            assert data.startswith(b"\xff\xd8") and data.endswith(b"\xff\xd9")
            assert call("get_ui_state") == state
            check_pose(camera)
        assert call("save_scene", path=path, thumbnail=False)["thumbnail"] is None
        assert icon.read_bytes() == data
        call("save_scene", path=path + "-backup", thumbnail=False)
        assert not (folder / "test-backup.jpg").exists()
        call("save_scene", path=path, thumbnail="invalid", expect_error=True)
        # Force JSON publication to fail after publishing the JPG. Recover the old icon.
        scene.unlink()
        scene.mkdir()
        icon.write_bytes(b"original")
        call("save_scene", path=path, expect_error=True)
        assert icon.read_bytes() == b"original"
        scene.rmdir()
        with ThreadPoolExecutor(max_workers=3) as pool:
            jobs = [pool.submit(call, "save_scene", path=path + str(i)) for i in range(3)]
            for job in jobs:
                assert (root / job.result()["thumbnail"]).exists()
        assert all(f.suffix in (".jpg", ".json") for f in folder.iterdir())
        assert call("get_ui_state") == state
        check_pose(camera)
    print("Scene, thumbnail, overwrite, JSON-only, rollback, concurrency and UI checks passed.")


if __name__ == "__main__":
    test_save()
