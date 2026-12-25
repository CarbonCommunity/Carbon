using System.Collections;
using Ferrite;

namespace Tests.FallbackShapes
{
	public class DerivedHandler : MonoBehaviour
	{
		protected virtual void Awake() { }
		protected virtual void OnDestroy() { }
	}

	public class CustomBehaviour : MonoBehaviour
	{
	}

	public class PrivateHandlerHost
	{
		private class PrivateHandler : DerivedHandler
		{
			protected override void Awake() { }
			protected override void OnDestroy() { }
			public void OnCanAcceptItem(object item) { }
		}

		private class PrivateHotWatcher : MonoBehaviour
		{
			private void Awake() { }
			private void LateUpdate() { }
		}
	}

	public class NestedPayloadHost
	{
		internal class PayloadComponent : MonoBehaviour
		{
			private class PayloadItem
			{
				public string Name;
			}

			private IEnumerator Download(PayloadItem item)
			{
				yield break;
			}

			private void OnDestroy() { }
			public void Add(string name) { }
		}
	}

	public class RequestHost
	{
		internal class RequestComponent : MonoBehaviour
		{
			private class RequestData
			{
				public string Url;
			}

			private void Enqueue(RequestData request) { }
			public void QueueDownload(string url) { }
		}
	}

	public class InheritedHost
	{
		private class InheritedComponent : CustomBehaviour
		{
			private void Awake() { }
			private void OnDestroy() { }
			public void Init() { }
		}
	}

	public class VisibleComponent : MonoBehaviour
	{
		public void Update() { }
	}
}
