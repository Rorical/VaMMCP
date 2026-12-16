using System;
using System.IO;
using System.Text;
using MVR.FileManagementSecure;
using SimpleJSON;
using UnityEngine;
using VamFiles = MVR.FileManagement.FileManager;

namespace VaMMCP.Api {
	public partial class VaMApi {
		private static Action PrepareFrame(bool hide) {
			SuperController sc = SC;
			if (sc.isLoading) throw new ApiError("wait for VaM to finish loading");
			if (!hide) return null;
			RequireMonitorUI(sc);
			if (sc.worldUIActivated) throw new ApiError("close the world menu before a clean capture");
			bool visible = MonitorVisible(sc);
			bool hud = sc.MainHUDVisible;
			if (hud && (!visible || !sc.MainHUDAnchoredOnMonitor))
				throw new ApiError("hide the detached main HUD before a clean capture");
			if (!visible) return null;
			Action restore = () => ApplyVisibility(sc, visible, hud);
			try {
				ApplyVisibility(sc, false, false);
				return restore;
			} catch {
				restore();
				throw;
			}
		}

		// DAZSkinV2 and DAZSkinWrap submit transient meshes in LateUpdate.
		// Read the completed Unity back buffer after all cameras have drawn.
		private static byte[] ReadFrame(int w, int h, bool thumbnail) {
			int sw = Screen.width, sh = Screen.height;
			if (sw < 2 || sh < 2) throw new ApiError("no active VaM window framebuffer");
			int rw = thumbnail ? Math.Min(sw, sh) : sw;
			int rh = thumbnail ? rw : sh;
			RenderTexture previous = RenderTexture.active;
			bool srgb = GL.sRGBWrite;
			RenderTexture target = null;
			Texture2D screen = null, output = null;
			try {
				RenderTexture.active = null;
				screen = new Texture2D(rw, rh, TextureFormat.RGB24, false);
				screen.ReadPixels(new Rect((sw-rw)/2, (sh-rh)/2, rw, rh), 0, 0, false);
				screen.Apply(false, false);
				Texture2D image = screen;
				if (rw != w || rh != h) {
					// Keep the whole viewport for PNGs. Only the square scene icon crops.
					float ratio = Mathf.Min((float)w/rw, (float)h/rh);
					int tw = Mathf.Max(1, Mathf.RoundToInt(rw*ratio));
					int th = Mathf.Max(1, Mathf.RoundToInt(rh*ratio));
					target = RenderTexture.GetTemporary(tw, th, 0, RenderTextureFormat.ARGB32, RenderTextureReadWrite.sRGB);
					GL.sRGBWrite = QualitySettings.activeColorSpace == ColorSpace.Linear;
					Graphics.Blit(screen, target);
					RenderTexture.active = target;
					output = new Texture2D(w, h, TextureFormat.RGB24, false);
					if (tw != w || th != h) output.LoadRawTextureData(new byte[3*w*h]);
					output.ReadPixels(new Rect(0, 0, tw, th), (w-tw)/2, (h-th)/2, false);
					output.Apply(false, false);
					image = output;
				}
				byte[] bytes = thumbnail ? image.EncodeToJPG(94) : image.EncodeToPNG();
				if (bytes == null || bytes.Length == 0) throw new ApiError("image encoding failed");
				return bytes;
			} finally {
				GL.sRGBWrite = srgb;
				RenderTexture.active = previous;
				if (target != null) RenderTexture.ReleaseTemporary(target);
				if (screen != null) UnityEngine.Object.Destroy(screen);
				if (output != null) UnityEngine.Object.Destroy(output);
			}
		}

		public JSONNode CaptureView(JSONNode args) {
			int w = (int)Num(args, "width", 1280);
			int h = (int)Num(args, "height", 720);
			if (w < 64 || h < 64 || w > 4096 || h > 4096) throw new ApiError("width and height must be 64 to 4096");
			bool hide = Has(args, "hide_ui") && ReadFlag(args, "hide_ui");
			bool inline = Bool(args, "return_image", false);
			string path = S(args, "path");
			if (path == "") path = "Saves/PluginData/vam-mcp/preview.png";
			return Mt.RunAtFrameEnd<JSONNode>(() => PrepareFrame(hide), () => {
				byte[] bytes = ReadFrame(w, h, false);
				FileManagerSecure.CreateDirectory("Saves/PluginData/vam-mcp");
				FileManagerSecure.WriteAllBytes(path, bytes);
				JSONClass r = new JSONClass();
				r["path"] = path;
				r["width"] = JSONRaw.Num(w);
				r["height"] = JSONRaw.Num(h);
				r["source_width"] = JSONRaw.Num(Screen.width);
				r["source_height"] = JSONRaw.Num(Screen.height);
				r["bytes"] = JSONRaw.Num(bytes.Length);
				if (inline && bytes.Length <= MaxInlineImageBytes) {
					r["image_base64"] = Convert.ToBase64String(bytes);
					r["image_mime"] = "image/png";
				} else if (inline) r["note"] = "image too large to inline. Read it from path instead";
				return r;
			});
		}

		public JSONNode SaveScene(JSONNode args) {
			bool thumbnail = !Has(args, "thumbnail") || ReadFlag(args, "thumbnail");
			string path = S(args, "path").Replace('\\','/');
			if (path == "") path = "Saves/scene/VaMMCP_" + Timestamp() + ".json";
			if (!path.EndsWith(".json", StringComparison.OrdinalIgnoreCase)) path += ".json";
			if (!path.StartsWith("Saves/scene/", StringComparison.OrdinalIgnoreCase) ||
				path.IndexOf(':') >= 0 || path.Contains("../") || Path.GetFileNameWithoutExtension(path).Trim() == "")
				throw new ApiError("use a relative JSON path under Saves/scene/");
			if (!thumbnail) return Mt.Run(() => WriteScene(path, null));
			return Mt.RunAtFrameEnd(() => PrepareFrame(true), () => WriteScene(path, ReadFrame(512, 512, true)));
		}

		private static JSONNode WriteScene(string path, byte[] jpeg) {
			SuperController sc = SC;
			if (sc.isLoading) throw new ApiError("wait for VaM to finish loading");
			string root = Path.GetFullPath(Path.Combine(Application.dataPath, "../Saves/scene"));
			string file = Path.GetFullPath(Path.Combine(root, path.Substring("Saves/scene/".Length)));
			if (!file.StartsWith(root + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase) ||
				!VamFiles.IsSecureWritePath(file)) throw new ApiError("invalid VaM scene path");
			Directory.CreateDirectory(Path.GetDirectoryName(file));
			// GetSaveJSON may temporarily move the rig to the stored scene load position.
			Transform rig = sc.navigationRig;
			Transform cam = sc.MonitorCenterCamera != null ? sc.MonitorCenterCamera.transform : null;
			Vector3 pos = rig != null ? rig.position : Vector3.zero;
			Quaternion rot = rig != null ? rig.rotation : Quaternion.identity;
			Vector3 local = cam != null ? cam.localPosition : Vector3.zero;
			Quaternion look = cam != null ? cam.localRotation : Quaternion.identity;
			float height = sc.playerHeightAdjust;
			string oldDir = VamFiles.CurrentSaveDir;
			if (sc.onBeforeSceneSaveHandlers != null) sc.onBeforeSceneSaveHandlers();
			try {
				VamFiles.SetSaveDirFromFilePath(file, true);
				JSONClass scene = sc.GetSaveJSON(null, true, true);
				if (scene == null || scene["atoms"] == null || scene["atoms"].Count == 0)
					throw new ApiError("VaM did not serialize the scene");
				StringBuilder json = new StringBuilder();
				scene.ToString("", json);
				CommitScene(file, Encoding.UTF8.GetBytes(json.ToString()), jpeg);
			} finally {
				if (string.IsNullOrEmpty(oldDir)) VamFiles.SetNullSaveDir();
				else VamFiles.SetSaveDir(oldDir, false);
				if (rig != null) rig.SetPositionAndRotation(pos, rot);
				if (sc.playerHeightAdjust != height) sc.playerHeightAdjust = height;
				if (cam != null) { cam.localPosition = local; cam.localRotation = look; }
				if (sc.onSceneSavedHandlers != null) sc.onSceneSavedHandlers();
			}
			JSONClass r = new JSONClass();
			r["saved"] = path;
			r["thumbnail"] = jpeg == null ? (JSONNode)JSONRaw.Null() : new JSONData(Path.ChangeExtension(path, ".jpg"));
			return r;
		}

		// Stage both payloads next to their targets. Publish the JSON last so a
		// failed thumbnail never replaces a working scene or drops its old icon.
		private static void CommitScene(string file, byte[] json, byte[] jpeg) {
			string[] targets = jpeg == null ? new[] { file } : new[] { Path.ChangeExtension(file, ".jpg"), file };
			string id = "." + Guid.NewGuid().ToString("N");
			bool[] moved = new bool[targets.Length], published = new bool[targets.Length];
			bool committed = false;
			try {
				for (int i = 0; i < targets.Length; i++)
					File.WriteAllBytes(targets[i] + id, targets[i] == file ? json : jpeg);
				for (int i = 0; i < targets.Length; i++) {
					string target = targets[i];
					if (File.Exists(target)) {
						File.Move(target, target + id + ".bak");
						moved[i] = true;
					}
					File.Move(target + id, target);
					published[i] = true;
				}
				committed = true;
			} finally {
				for (int i = targets.Length - 1; i >= 0; i--) {
					string target = targets[i], temp = target + id, backup = temp + ".bak";
					try {
						if (!committed && published[i]) File.Delete(target);
						if (!committed && moved[i]) File.Move(backup, target);
						if (committed && moved[i]) File.Delete(backup);
						if (File.Exists(temp)) File.Delete(temp);
					} catch (Exception e) {
						Log.Error("Check scene save files at " + temp + ": " + e.Message);
					}
				}
			}
		}
	}
}
