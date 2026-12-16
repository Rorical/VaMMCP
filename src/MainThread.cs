using System;
using System.Collections;
using System.Collections.Generic;
using System.Threading;

namespace VaMMCP {
	/// <summary>
	/// Marshals work from MCP HTTP worker threads onto the Unity main thread.
	/// Plugin.Update() drains the queue every frame.
	/// (No ConcurrentQueue / ManualResetEventSlim: VaM runs the .NET 3.5 API level.)
	/// </summary>
	public class MainThreadDispatcher {
		private readonly object gate = new object();
		private Queue<Action> queue = new Queue<Action>();

		public void Enqueue(Action action) {
			lock (gate) {
				queue.Enqueue(action);
			}
		}

		// Defer later calls until the frame has been captured and the HUD restored.
		private Action cancelFrame;

		public void CancelFrame() {
			if (cancelFrame != null) cancelFrame();
		}

		public void Update() {
			// A skipped render must not strand a hidden HUD.
			CancelFrame();
			int count;
			lock (gate) count = queue.Count;
			while (count-- > 0 && cancelFrame == null) {
				Action action;
				lock (gate) action = queue.Dequeue();
				try {
					action();
				} catch (Exception e) {
					Log.Error("main-thread op failed: " + e);
				}
			}
		}

		private static IEnumerator EndOfFrame(Action complete) {
			yield return new UnityEngine.WaitForEndOfFrame();
			complete();
		}

		// Only the HTTP thread waits. Expired requests must not start delayed saves.
		public T RunAtFrameEnd<T>(Func<Action> prepare, Func<T> capture) {
			object sync = new object();
			bool finished = false;
			T result = default(T);
			Exception error = null;
			Enqueue(delegate {
				lock (sync) if (finished) return;
				Action restore = null;
				Action abort = null;
				Action<bool> finish = delegate(bool rendered) {
					if (cancelFrame != abort) return;
					cancelFrame = null;
					lock (sync) {
						try {
							try {
								if (!finished && rendered) result = capture();
								else if (error == null) error = new ApiError("VaM skipped rendering. Restore its window and retry.");
							} finally {
								if (restore != null) restore();
							}
						} catch (Exception e) {
							error = e;
						} finally {
							finished = true;
							Monitor.PulseAll(sync);
						}
					}
				};
				abort = () => finish(false);
				cancelFrame = abort;
				try {
					restore = prepare();
					Plugin.instance.StartCoroutine(EndOfFrame(() => finish(true)));
				} catch (Exception e) {
					error = e;
					abort();
				}
			});
			lock (sync) {
				if (!finished && !Monitor.Wait(sync, 30000) && !finished) {
					finished = true;
					throw new ApiError("timed out waiting for a rendered VaM frame");
				}
				if (error != null) throw error;
				return result;
			}
		}

		/// <summary>Run f on the main thread and block the caller until it completes.</summary>
		public T Run<T>(Func<T> f, int timeoutMs = 30000) {
			Exception error = null;
			T result = default(T);
			ManualResetEvent done = new ManualResetEvent(false);
			Enqueue(delegate {
				try {
					result = f();
				} catch (Exception e) {
					error = e;
				} finally {
					done.Set();
				}
			});
			if (!done.WaitOne(timeoutMs)) {
				throw new ApiError("timed out waiting for the VaM main thread (" + timeoutMs + " ms)");
			}
			if (error != null) {
				throw error;
			}
			return result;
		}

		public void Run(Action a, int timeoutMs = 30000) {
			Run(delegate {
				a();
				return 0;
			}, timeoutMs);
		}
	}
}
