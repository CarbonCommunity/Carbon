using System.Collections;
using Ferrite;
using Ferrite.Lifecycle;

namespace Tests
{
	public class RequiredA : MonoBehaviour { }
	public class RequiredB : MonoBehaviour { }
	public class RequiredC : MonoBehaviour { }

	public abstract class InheritedBase : MonoBehaviour
	{
		public virtual void OnEnable() { }
		public void Update() { }
		public void OnDestroy() { }
	}

	public abstract class InheritedMiddle : InheritedBase
	{
		public override void OnEnable() { }
	}

	public class InheritedComponent : InheritedMiddle
	{
		public sealed override void OnEnable() { }
		public new void Update() { }
	}

	public class MessageComponent : MonoBehaviour
	{
		public void Take(int value) { }
		public void Take(int? value) { }
		public void Take(long value) { }
		public void Take(string value) { }
		public void Take(object value) { }
		public void Take(params object[] values) { }
		public void Echo(int? value) { }
		public void Echo(dynamic value) { }
		public void Zero() { }
		public void Zero(int value) { }
		public void Multi(int left, int right) { }
		public void ByRef(ref int value) { }
		public void Numeric(int value) { }
		public void Numeric(long value) { }
		public void ParamsOnly(params object[] values) { }
	}

	public class GenericBase<T> : MonoBehaviour
		where T : class, new()
	{
		public void Awake() { }
		public void Execute(T value) { }
	}

	public class GenericBaseComponent : GenericBase<object>
	{
		public void Update() { }
	}

	[DefaultExecutionOrder(-15)]
	[DisallowMultipleComponent]
	[RequireComponent(typeof(RequiredA), typeof(RequiredB))]
	[RequireComponent(typeof(RequiredA))]
	[RequireComponent(typeof(RequiredC))]
	public class AttributeComponent : MonoBehaviour
	{
		public void Update() { }
	}

	public class CoroutineComponent : MonoBehaviour
	{
		public IEnumerator Start()
		{
			yield break;
		}

		public IEnumerator CustomRoutine(int value)
		{
			yield return null;
		}
	}

	public class PhysicalComponent : MonoBehaviour
	{
		public void OnCollisionEnter(Collision value) { }
		public void OnCollisionStay() { }
		public void OnTriggerEnter(Collider value) { }
		public void OnJointBreak(float value) { }
		public void OnApplicationFocus(bool focused) { }
		public void OnBecameVisible() { }
		public void OnBecameInvisible() { }
		public void OnAnimatorMove() { }
	}

	public class ProtectedConstructorComponent : MonoBehaviour
	{
		protected ProtectedConstructorComponent() { }
		public void Update() { }
	}
}
