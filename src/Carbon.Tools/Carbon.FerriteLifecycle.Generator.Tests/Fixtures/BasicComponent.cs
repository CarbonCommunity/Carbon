using Ferrite;
using Ferrite.Lifecycle;

namespace Tests
{
	public class SimpleComponent : MonoBehaviour
	{
		public void Awake() { }
		public void OnEnable() { }
		public void OnDisable() { }
		public void OnDestroy() { }
		public void OnApplicationQuit() { }
		public void OnBeforeTransformParentChanged() { }
		public void OnTransformParentChanged() { }
		public void OnTransformChildrenChanged() { }
		public void FixedUpdate() { }
		public void Update() { }
		public void LateUpdate() { }
	}
}
