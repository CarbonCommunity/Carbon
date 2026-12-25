using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Xunit;

namespace Carbon.FerriteLifecycle.Tests;

public sealed partial class GeneratorTests
{
	private const string Stubs = """
		using System;
		using System.Collections;
		using System.Collections.Generic;
		using System.Reflection;

		namespace Ferrite
		{
			public class Collision { public int Id; }
			public class Collider { public int Id; }
			public class Coroutine { }

			public class MonoBehaviour
			{
				public static int StartCoroutineCalls;
				public static List<object> StartedRoutines = new List<object>();

				public Coroutine StartCoroutine(IEnumerator routine)
				{
					StartCoroutineCalls++;
					StartedRoutines.Add(routine);
					return new Coroutine();
				}
			}

			[AttributeUsage(AttributeTargets.Class)]
			public class DefaultExecutionOrder : Attribute
			{
				public int order { get; }

				public DefaultExecutionOrder(int order)
				{
					this.order = order;
				}
			}

			[AttributeUsage(AttributeTargets.Class, AllowMultiple = true)]
			public sealed class RequireComponent : Attribute
			{
				internal readonly Type m_Type0;
				internal readonly Type m_Type1;
				internal readonly Type m_Type2;

				public RequireComponent(Type requiredComponent)
				{
					m_Type0 = requiredComponent;
				}

				public RequireComponent(Type requiredComponent, Type requiredComponent2)
				{
					m_Type0 = requiredComponent;
					m_Type1 = requiredComponent2;
				}

				public RequireComponent(Type requiredComponent, Type requiredComponent2, Type requiredComponent3)
				{
					m_Type0 = requiredComponent;
					m_Type1 = requiredComponent2;
					m_Type2 = requiredComponent3;
				}
			}

			[AttributeUsage(AttributeTargets.Class, Inherited = false)]
			public sealed class DisallowMultipleComponent : Attribute
			{
			}
		}

		namespace Ferrite.Lifecycle
		{
			[Flags]
			public enum ScriptMessages : uint
			{
				None = 0,
				Awake = 1,
				OnEnable = 2,
				Start = 4,
				StartRoutine = 8,
				FixedUpdate = 0x10,
				Update = 0x20,
				LateUpdate = 0x40,
				OnDisable = 0x80,
				OnDestroy = 0x100,
				OnApplicationQuit = 0x200,
				OnBeforeTransformParentChanged = 0x400,
				OnTransformParentChanged = 0x800,
				OnTransformChildrenChanged = 0x1000,
				OnCollisionEnter = 0x2000,
				OnCollisionStay = 0x4000,
				OnCollisionExit = 0x8000,
				OnTriggerEnter = 0x10000,
				OnTriggerStay = 0x20000,
				OnTriggerExit = 0x40000,
				OnJointBreak = 0x80000,
				OnApplicationFocus = 0x100000,
				OnBecameVisible = 0x200000,
				OnBecameInvisible = 0x400000,
				OnAnimatorMove = 0x800000
			}

			public enum ScriptMessage
			{
				Awake,
				OnEnable,
				Start,
				OnDisable,
				OnDestroy,
				OnApplicationQuit,
				OnBeforeTransformParentChanged,
				OnTransformParentChanged,
				OnTransformChildrenChanged,
				OnCollisionEnter,
				OnCollisionStay,
				OnCollisionExit,
				OnTriggerEnter,
				OnTriggerStay,
				OnTriggerExit,
				OnJointBreak
			}

			public abstract class ScriptType
			{
				public static List<string> Diagnostics = new List<string>();

				public Type Type { get; }
				public ScriptMessages Messages { get; protected set; }
				public Type OutsideBase { get; }
				public int DefaultOrder { get; }
				public virtual bool DisallowMultiple => false;
				public virtual Type[] RequiredComponents => null;

				protected ScriptType(Type type, ScriptMessages messages, int executionOrder, Type outsideBase)
				{
					Type = type;
					Messages = messages;
					OutsideBase = outsideBase;
					DefaultOrder = executionOrder;
				}

				public virtual bool CanCreate => false;
				public virtual MonoBehaviour Create() => throw new InvalidOperationException();
				public virtual void Invoke(MonoBehaviour target, ScriptMessage message) { }
				public virtual void InvokeWith(MonoBehaviour target, ScriptMessage message, object argument) { }
				public virtual void InvokeWith(MonoBehaviour target, ScriptMessage message, float value) { }
				public virtual IEnumerator StartRoutine(MonoBehaviour target) => null;
				public virtual void FixedUpdateOne(MonoBehaviour target) { }
				public virtual void UpdateOne(MonoBehaviour target) { }
				public virtual void LateUpdateOne(MonoBehaviour target) { }
				public virtual bool Send(MonoBehaviour target, string name, object value, ref bool called) => false;
				public virtual bool SendMessage(MonoBehaviour target, string name, object value) => false;
				public bool SendToOutsideBase(MonoBehaviour target, string name, object value, ref bool called) => false;
				public bool SendMessageToOutsideBase(MonoBehaviour target, string name, object value) => false;
				public static void MessageArgumentCount(MonoBehaviour target, string name, int given, int required) => Diagnostics.Add("count:" + name + ":" + given + ":" + required);
				public static void MessageNotFound(MonoBehaviour target, string name) => Diagnostics.Add("notfound:" + name);
				public static void MessageByRef(MonoBehaviour target, string name) => Diagnostics.Add("byref:" + name);
			}

			public sealed class ReflectionScriptType : ScriptType
			{
				private sealed class MessageTarget
				{
					private const BindingFlags Visible = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;

					private MethodInfo Method;
					private MethodInfo[] Candidates;

					public static MessageTarget Find(Type type, string name)
					{
						Type type2 = type;
						while ((object)type2 != null && type2 != typeof(MonoBehaviour))
						{
							MethodInfo methodInfo = null;
							MethodInfo[] methods = type2.GetMethods(BindingFlags.DeclaredOnly | BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
							foreach (MethodInfo methodInfo2 in methods)
							{
								if (methodInfo2.Name == name && !methodInfo2.IsSpecialName && !methodInfo2.IsGenericMethodDefinition)
								{
									methodInfo = methodInfo2;
									break;
								}
							}
							if ((object)methodInfo != null)
							{
								List<MethodInfo> list = new List<MethodInfo>();
								methods = type2.GetMethods(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
								foreach (MethodInfo methodInfo3 in methods)
								{
									if (!(methodInfo3.Name != name) && !methodInfo3.IsSpecialName && !methodInfo3.IsGenericMethodDefinition && typeof(MonoBehaviour).IsAssignableFrom(methodInfo3.DeclaringType) && !(methodInfo3.DeclaringType == typeof(MonoBehaviour)))
									{
										ParameterInfo[] parameters = methodInfo3.GetParameters();
										if (parameters.Length == 1 && !parameters[0].ParameterType.IsByRef)
										{
											list.Add(methodInfo3);
										}
									}
								}
								return new MessageTarget
								{
									Method = methodInfo,
									Candidates = BySpecificity(list)
								};
							}
							type2 = type2.BaseType;
						}
						return null;
					}

					public void Send(MonoBehaviour target, string name, object value)
					{
						ParameterInfo[] parameters = Method.GetParameters();
						if (parameters.Length == 0)
						{
							Call(Method, target, null);
							return;
						}
						if (value == null || parameters.Length > 1)
						{
							ScriptType.MessageArgumentCount(target, name, (value != null) ? 1 : 0, parameters.Length);
							return;
						}
						Type parameterType = parameters[0].ParameterType;
						if (parameterType.IsByRef)
						{
							ScriptType.MessageByRef(target, name);
							return;
						}
						if ((parameterType == typeof(int) || parameterType == typeof(float) || parameterType == typeof(double)) && (value is int || value is float || value is double) && value.GetType() != parameterType)
						{
							Call(Method, target, new object[1] { ToNumber(value, parameterType) });
							return;
						}
						MethodInfo[] candidates = Candidates;
						foreach (MethodInfo methodInfo in candidates)
						{
							if (Takes(methodInfo.GetParameters()[0].ParameterType, value, out var converted))
							{
								Call(methodInfo, target, new object[1] { converted });
								return;
							}
						}
						candidates = Candidates;
						foreach (MethodInfo methodInfo2 in candidates)
						{
							ParameterInfo parameterInfo = methodInfo2.GetParameters()[0];
							if (parameterInfo.ParameterType.IsArray && parameterInfo.IsDefined(typeof(ParamArrayAttribute), inherit: false) && Takes(parameterInfo.ParameterType.GetElementType(), value, out var converted2))
							{
								Array array = Array.CreateInstance(parameterInfo.ParameterType.GetElementType(), 1);
								array.SetValue(converted2, 0);
								Call(methodInfo2, target, new object[1] { array });
								return;
							}
						}
						ScriptType.MessageNotFound(target, name);
					}

					private static void Call(MethodInfo method, MonoBehaviour target, object[] arguments)
					{
						object obj = method.Invoke(target, BindingFlags.DoNotWrapExceptions, null, arguments, null);
						if (method.ReturnType == typeof(IEnumerator) && obj is IEnumerator routine)
						{
							target.StartCoroutine(routine);
						}
					}

					private static object ToNumber(object value, Type to)
					{
						if (to == typeof(int))
						{
							if (!(value is float num))
							{
								if (value is double num2)
								{
									return (int)num2;
								}
								return value;
							}
							return (int)num;
						}
						if (to == typeof(float))
						{
							if (!(value is int num3))
							{
								if (value is double num4)
								{
									return (float)num4;
								}
								return value;
							}
							return (float)num3;
						}
						if (!(value is int num5))
						{
							if (value is float num6)
							{
								return (double)num6;
							}
							return value;
						}
						return (double)num5;
					}

					private static bool Takes(Type parameter, object value, out object converted)
					{
						converted = value;
						if (parameter.IsInstanceOfType(value))
						{
							return true;
						}
						Type type = value.GetType();
						if (!type.IsPrimitive || !parameter.IsPrimitive || !Widens(Type.GetTypeCode(type), Type.GetTypeCode(parameter)))
						{
							return false;
						}
						object value2 = ((value is char c) ? ((object)(ushort)c) : value);
						converted = ((parameter == typeof(char)) ? ((object)(char)Convert.ToUInt16(value2, System.Globalization.CultureInfo.InvariantCulture)) : Convert.ChangeType(value2, parameter, System.Globalization.CultureInfo.InvariantCulture));
						return true;
					}

					public static bool Widens(TypeCode from, TypeCode to)
					{
						switch (to)
						{
						case TypeCode.Int16:
							return from == TypeCode.SByte || from == TypeCode.Byte;
						case TypeCode.UInt16:
							return from == TypeCode.Char || from == TypeCode.Byte;
						case TypeCode.Char:
							return from == TypeCode.Byte || from == TypeCode.UInt16;
						case TypeCode.Int32:
							return (uint)(from - 4) <= 4u;
						case TypeCode.UInt32:
							return from == TypeCode.Char || from == TypeCode.Byte || from == TypeCode.UInt16;
						case TypeCode.Int64:
							return (uint)(from - 4) <= 6u;
						case TypeCode.UInt64:
						{
							bool result;
							switch (from)
							{
							case TypeCode.Char:
							case TypeCode.Byte:
							case TypeCode.UInt16:
							case TypeCode.UInt32:
								result = true;
								break;
							default:
								result = false;
								break;
							}
							return result;
						}
						case TypeCode.Single:
							return (uint)(from - 4) <= 8u;
						case TypeCode.Double:
							return (uint)(from - 4) <= 9u;
						default:
							return false;
						}
					}

					private static bool MoreSpecific(Type a, Type b)
					{
						if (a != b)
						{
							if (!b.IsAssignableFrom(a))
							{
								if (a.IsPrimitive && b.IsPrimitive)
								{
									return Widens(Type.GetTypeCode(a), Type.GetTypeCode(b));
								}
								return false;
							}
							return true;
						}
						return false;
					}

					private static MethodInfo[] BySpecificity(List<MethodInfo> candidates)
					{
						MethodInfo[] array = new MethodInfo[candidates.Count];
						for (int i = 0; i < array.Length; i++)
						{
							int index = 0;
							for (int j = 0; j < candidates.Count; j++)
							{
								Type parameterType = candidates[j].GetParameters()[0].ParameterType;
								bool flag = false;
								for (int k = 0; k < candidates.Count; k++)
								{
									if (flag)
									{
										break;
									}
									flag = k != j && MoreSpecific(candidates[k].GetParameters()[0].ParameterType, parameterType);
								}
								if (!flag)
								{
									index = j;
									break;
								}
							}
							array[i] = candidates[index];
							candidates.RemoveAt(index);
						}
						return array;
					}
				}

				private const BindingFlags Declared = BindingFlags.DeclaredOnly | BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;

				private readonly MethodInfo[] _messages = new MethodInfo[9];
				private readonly MethodInfo[] _physics = new MethodInfo[7];
				private readonly MethodInfo _fixedUpdate;
				private readonly MethodInfo _update;
				private readonly MethodInfo _lateUpdate;
				private readonly Dictionary<string, MethodInfo> _byName = new Dictionary<string, MethodInfo>(StringComparer.Ordinal);
				private readonly Dictionary<string, MessageTarget> _sendMessages = new Dictionary<string, MessageTarget>(StringComparer.Ordinal);
				private readonly Type _type;
				private readonly ConstructorInfo _constructor;
				private readonly bool _disallowMultiple;
				private readonly Type[] _required;

				public override bool CanCreate => (object)_constructor != null;
				public override bool DisallowMultiple => _disallowMultiple;
				public override Type[] RequiredComponents => _required;

				public ReflectionScriptType(Type type)
					: base(type, Find(type), OrderOf(type), null)
				{
					_type = type;
					_disallowMultiple = type.IsDefined(typeof(DisallowMultipleComponent), inherit: false);
					var required = new List<Type>();
					foreach (RequireComponent component in type.GetCustomAttributes<RequireComponent>(inherit: true))
					{
						if (component.m_Type0 != null)
						{
							required.Add(component.m_Type0);
						}
						if (component.m_Type1 != null)
						{
							required.Add(component.m_Type1);
						}
						if (component.m_Type2 != null)
						{
							required.Add(component.m_Type2);
						}
					}
					_required = required.Count == 0 ? null : required.ToArray();
					for (ScriptMessage scriptMessage = ScriptMessage.Awake; scriptMessage <= ScriptMessage.OnTransformChildrenChanged; scriptMessage++)
					{
						_messages[(int)scriptMessage] = Lookup(type, scriptMessage.ToString(), scriptMessage == ScriptMessage.Start);
					}
					for (ScriptMessage scriptMessage2 = ScriptMessage.OnCollisionEnter; scriptMessage2 <= ScriptMessage.OnJointBreak; scriptMessage2++)
					{
						_physics[(int)(scriptMessage2 - 9)] = LookupWith(type, scriptMessage2.ToString(), ParameterOf(scriptMessage2));
					}
					_fixedUpdate = Lookup(type, "FixedUpdate", allowEnumerator: false);
					_update = Lookup(type, "Update", allowEnumerator: false);
					_lateUpdate = Lookup(type, "LateUpdate", allowEnumerator: false);
					if (!type.IsAbstract)
					{
						_constructor = type.GetConstructor(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic, Type.EmptyTypes);
					}
					Type type2 = type;
					while ((object)type2 != null && type2 != typeof(MonoBehaviour))
					{
						MethodInfo[] methods = type2.GetMethods(BindingFlags.DeclaredOnly | BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
						foreach (MethodInfo methodInfo in methods)
						{
							if (!methodInfo.IsSpecialName && !methodInfo.IsGenericMethodDefinition && methodInfo.GetParameters().Length <= 1)
							{
								_byName.TryAdd(methodInfo.Name, methodInfo);
							}
						}
						type2 = type2.BaseType;
					}
				}

				public override MonoBehaviour Create()
				{
					return (MonoBehaviour)(_constructor ?? throw new InvalidOperationException($"{Type} has no parameterless constructor.")).Invoke(null);
				}

				public override void Invoke(MonoBehaviour target, ScriptMessage message)
				{
					_messages[(int)message]?.Invoke(target, null);
				}

				public override void InvokeWith(MonoBehaviour target, ScriptMessage message, object argument)
				{
					int num = (int)(message - 9);
					if ((uint)num < (uint)_physics.Length)
					{
						MethodInfo methodInfo = _physics[num];
						methodInfo?.Invoke(target, (methodInfo.GetParameters().Length == 0) ? null : new object[1] { argument });
					}
				}

				public override void InvokeWith(MonoBehaviour target, ScriptMessage message, float value)
				{
					int num = (int)(message - 9);
					if ((uint)num < (uint)_physics.Length)
					{
						MethodInfo methodInfo = _physics[num];
						methodInfo?.Invoke(target, (methodInfo.GetParameters().Length == 0) ? null : new object[1] { value });
					}
				}

				public override IEnumerator StartRoutine(MonoBehaviour target)
				{
					return _messages[2]?.Invoke(target, null) as IEnumerator;
				}

				public override void FixedUpdateOne(MonoBehaviour target)
				{
					_fixedUpdate?.Invoke(target, null);
				}

				public override void UpdateOne(MonoBehaviour target)
				{
					_update?.Invoke(target, null);
				}

				public override void LateUpdateOne(MonoBehaviour target)
				{
					_lateUpdate?.Invoke(target, null);
				}

				public override bool Send(MonoBehaviour target, string name, object value, ref bool called)
				{
					if (!_byName.TryGetValue(name, out var value2))
					{
						return false;
					}
					ParameterInfo[] parameters = value2.GetParameters();
					if (parameters.Length == 0)
					{
						value2.Invoke(target, null);
						called = true;
					}
					else if (value != null && parameters[0].ParameterType.IsInstanceOfType(value))
					{
						value2.Invoke(target, new object[1] { value });
						called = true;
					}
					return true;
				}

				public override bool SendMessage(MonoBehaviour target, string name, object value)
				{
					MessageTarget value2;
					lock (_sendMessages)
					{
						if (!_sendMessages.TryGetValue(name, out value2))
						{
							value2 = (_sendMessages[name] = MessageTarget.Find(_type, name));
						}
					}
					if (value2 == null)
					{
						return false;
					}
					value2.Send(target, name, value);
					return true;
				}

				private static int OrderOf(Type type)
				{
					return type.GetCustomAttribute<DefaultExecutionOrder>(inherit: true)?.order ?? 0;
				}

				private static ScriptMessages Find(Type type)
				{
					ScriptMessages messages = ScriptMessages.None;
					Check("Awake", ScriptMessages.Awake);
					Check("OnEnable", ScriptMessages.OnEnable);
					Check("OnDisable", ScriptMessages.OnDisable);
					Check("OnDestroy", ScriptMessages.OnDestroy);
					Check("FixedUpdate", ScriptMessages.FixedUpdate);
					Check("Update", ScriptMessages.Update);
					Check("LateUpdate", ScriptMessages.LateUpdate);
					Check("OnApplicationQuit", ScriptMessages.OnApplicationQuit);
					Check("OnBeforeTransformParentChanged", ScriptMessages.OnBeforeTransformParentChanged);
					Check("OnTransformParentChanged", ScriptMessages.OnTransformParentChanged);
					Check("OnTransformChildrenChanged", ScriptMessages.OnTransformChildrenChanged);
					for (ScriptMessage scriptMessage = ScriptMessage.OnCollisionEnter; scriptMessage <= ScriptMessage.OnJointBreak; scriptMessage++)
					{
						if ((object)LookupWith(type, scriptMessage.ToString(), ParameterOf(scriptMessage)) != null)
						{
							messages |= (ScriptMessages)(1 << (int)(13 + (scriptMessage - 9)));
						}
					}
					Type type2 = type;
					while ((object)type2 != null && type2 != typeof(MonoBehaviour))
					{
						MethodInfo[] methods = type2.GetMethods(BindingFlags.DeclaredOnly | BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
						foreach (MethodInfo methodInfo in methods)
						{
							if (methodInfo.IsSpecialName || methodInfo.IsGenericMethodDefinition)
							{
								continue;
							}
							if (methodInfo.Name == "OnApplicationFocus")
							{
								messages |= ScriptMessages.OnApplicationFocus;
								continue;
							}
							string name = methodInfo.Name;
							if ((name == "OnBecameVisible" || name == "OnBecameInvisible") && methodInfo.GetParameters().Length == 0)
							{
								messages |= (ScriptMessages)((methodInfo.Name == "OnBecameVisible") ? 2097152 : 4194304);
							}
							else if (methodInfo.Name == "OnAnimatorMove" && methodInfo.GetParameters().Length == 0)
							{
								messages |= ScriptMessages.OnAnimatorMove;
							}
						}
						type2 = type2.BaseType;
					}
					MethodInfo methodInfo2 = Lookup(type, "Start", allowEnumerator: true);
					if ((object)methodInfo2 != null)
					{
						messages |= (ScriptMessages)((methodInfo2.ReturnType == typeof(IEnumerator)) ? 12 : 4);
					}
					return messages;
					void Check(string name2, ScriptMessages flag)
					{
						if ((object)Lookup(type, name2, allowEnumerator: false) != null)
						{
							messages |= flag;
						}
					}
				}

				private static string ParameterOf(ScriptMessage message)
				{
					switch (message)
					{
					case ScriptMessage.OnTriggerEnter:
					case ScriptMessage.OnTriggerStay:
					case ScriptMessage.OnTriggerExit:
						return "Ferrite.Collider";
					case ScriptMessage.OnJointBreak:
						return "System.Single";
					default:
						return "Ferrite.Collision";
					}
				}

				private static MethodInfo LookupWith(Type type, string name, string parameter)
				{
					Type type2 = type;
					while ((object)type2 != null && type2 != typeof(MonoBehaviour))
					{
						MethodInfo result = null;
						bool flag = false;
						MethodInfo[] methods = type2.GetMethods(BindingFlags.DeclaredOnly | BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
						foreach (MethodInfo methodInfo in methods)
						{
							if (methodInfo.Name != name || methodInfo.IsGenericMethodDefinition)
							{
								continue;
							}
							flag = true;
							ParameterInfo[] parameters = methodInfo.GetParameters();
							if (!(methodInfo.ReturnType != typeof(void)))
							{
								if (parameters.Length == 1 && parameters[0].ParameterType.FullName == parameter && !parameters[0].ParameterType.IsByRef)
								{
									return methodInfo;
								}
								if (parameters.Length == 0)
								{
									result = methodInfo;
								}
							}
						}
						if (flag)
						{
							return result;
						}
						type2 = type2.BaseType;
					}
					return null;
				}

				private static MethodInfo Lookup(Type type, string name, bool allowEnumerator)
				{
					Type type2 = type;
					while ((object)type2 != null && type2 != typeof(MonoBehaviour))
					{
						MethodInfo method = type2.GetMethod(name, BindingFlags.DeclaredOnly | BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic, null, Type.EmptyTypes, null);
						if ((object)method != null)
						{
							if (method.ReturnType == typeof(void) || (allowEnumerator && method.ReturnType == typeof(IEnumerator)))
							{
								return method;
							}
							return null;
						}
						type2 = type2.BaseType;
					}
					return null;
				}
			}

			public abstract class ScriptTableProvider
			{
				public abstract ScriptType Create(Type type);
			}

			[AttributeUsage(AttributeTargets.Assembly)]
			public sealed class ScriptTablesAttribute : Attribute
			{
				public ScriptTablesAttribute(Type provider) { }
			}
		}
		""";

	private static readonly MetadataReference[] References = CreateReferences();

	private static MetadataReference[] CreateReferences()
	{
		var paths = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
		{
			typeof(object).Assembly.Location,
			typeof(Enumerable).Assembly.Location,
			typeof(List<>).Assembly.Location,
			typeof(IEnumerator).Assembly.Location,
			typeof(System.Runtime.CompilerServices.UnsafeAccessorAttribute).Assembly.Location,
			typeof(System.Runtime.CompilerServices.DynamicAttribute).Assembly.Location,
			typeof(System.CodeDom.Compiler.GeneratedCodeAttribute).Assembly.Location,
			typeof(InvalidOperationException).Assembly.Location,
			typeof(System.Globalization.CultureInfo).Assembly.Location
		};

		return paths.Select(path => MetadataReference.CreateFromFile(path)).ToArray();
	}

	private sealed class Generated
	{
		public required Assembly Assembly { get; init; }
		public required string Source { get; init; }
		public required Compilation Compilation { get; init; }
		public required Diagnostic[] GeneratorDiagnostics { get; init; }
		public required string[] GeneratedFiles { get; init; }

		public Type Type(string name) => Assembly.GetType(name, throwOnError: true)!;

		public ScriptTable? Table(string typeName)
		{
			var providerType = Assembly.GetType("Ferrite.Generated.Lifecycle.ScriptTables", throwOnError: true)!;
			var provider = Activator.CreateInstance(providerType, nonPublic: true)!;
			var create = providerType.GetMethod("Create")!;
			var table = create.Invoke(provider, [Type(typeName)]);
			return table == null ? null : new ScriptTable(table, Assembly);
		}

		public ScriptTable Reflection(string typeName)
		{
			var reflectionType = Assembly.GetType("Ferrite.Lifecycle.ReflectionScriptType", throwOnError: true)!;
			var table = Activator.CreateInstance(reflectionType, BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic, null, [Type(typeName)], null)!;
			return new ScriptTable(table, Assembly);
		}
	}

	private sealed class ScriptTable(object table, Assembly assembly)
	{
		private readonly object _table = table;
		private readonly Assembly _assembly = assembly;

		public uint Messages => Convert.ToUInt32(_table.GetType().GetProperty("Messages")!.GetValue(_table)!);
		public Type? OutsideBase => (Type?)_table.GetType().GetProperty("OutsideBase")!.GetValue(_table);
		public bool CanCreate => (bool)_table.GetType().GetProperty("CanCreate")!.GetValue(_table)!;
		public int DefaultOrder => (int)_table.GetType().GetProperty("DefaultOrder")!.GetValue(_table)!;
		public bool DisallowMultiple => (bool)_table.GetType().GetProperty("DisallowMultiple")!.GetValue(_table)!;
		public Type[]? RequiredComponents => (Type[]?)_table.GetType().GetProperty("RequiredComponents")!.GetValue(_table);

		public uint Flag(string name) => Convert.ToUInt32(Enum.Parse(_assembly.GetType("Ferrite.Lifecycle.ScriptMessages")!, name));

		public object CreateInstance(string fullName)
		{
			return Activator.CreateInstance(_assembly.GetType(fullName, throwOnError: true)!)!;
		}

		public object? Create()
		{
			return _table.GetType().GetMethod("Create")!.Invoke(_table, null);
		}

		public void FixedUpdateOne(string targetTypeName) => FixedUpdateOne(CreateInstance(targetTypeName));

		public void FixedUpdateOne(object target)
		{
			_table.GetType().GetMethod("FixedUpdateOne")!.Invoke(_table, [target]);
		}

		public void UpdateOne(string targetTypeName) => UpdateOne(CreateInstance(targetTypeName));

		public void UpdateOne(object target)
		{
			_table.GetType().GetMethod("UpdateOne")!.Invoke(_table, [target]);
		}

		public void LateUpdateOne(string targetTypeName) => LateUpdateOne(CreateInstance(targetTypeName));

		public void LateUpdateOne(object target)
		{
			_table.GetType().GetMethod("LateUpdateOne")!.Invoke(_table, [target]);
		}

		public void InvokeMessage(string targetTypeName, string messageName) => InvokeMessage(CreateInstance(targetTypeName), messageName);

		public void InvokeMessage(object target, string messageName)
		{
			var method = _table.GetType().GetMethod("Invoke")!;
			var message = Enum.Parse(_assembly.GetType("Ferrite.Lifecycle.ScriptMessage")!, messageName);
			method.Invoke(_table, [target, message]);
		}

		public void InvokeWith(string targetTypeName, string messageName, object? argument) => InvokeWith(CreateInstance(targetTypeName), messageName, argument);

		public void InvokeWith(object target, string messageName, object? argument)
		{
			var message = Enum.Parse(_assembly.GetType("Ferrite.Lifecycle.ScriptMessage")!, messageName);
			var parameterType = argument is float ? typeof(float) : typeof(object);
			var method = _table.GetType().GetMethods().Single(x => x.Name == "InvokeWith" && x.GetParameters()[2].ParameterType == parameterType);
			method.Invoke(_table, [target, message, argument]);
		}

		public object? StartRoutine(string targetTypeName) => StartRoutine(CreateInstance(targetTypeName));

		public object? StartRoutine(object target)
		{
			return _table.GetType().GetMethod("StartRoutine")!.Invoke(_table, [target]);
		}

		public bool Send(string targetTypeName, string name, object? value, out bool called) => Send(CreateInstance(targetTypeName), name, value, out called);

		public bool Send(object target, string name, object? value, out bool called)
		{
			var method = _table.GetType().GetMethod("Send")!;
			var args = new object?[] { target, name, value, false };
			var result = (bool)method.Invoke(_table, args)!;
			called = (bool)args[3]!;
			return result;
		}

		public bool SendMessage(string targetTypeName, string name, object? value) => SendMessage(CreateInstance(targetTypeName), name, value);

		public bool SendMessage(object target, string name, object? value)
		{
			var method = _table.GetType().GetMethod("SendMessage")!;
			return (bool)method.Invoke(_table, [target, name, value])!;
		}
	}

	private static MetadataReference CompileReference(string source, string assemblyName)
	{
		var parseOptions = new CSharpParseOptions(LanguageVersion.Latest);
		var compilation = CSharpCompilation.Create(
			assemblyName,
			new[]
			{
				CSharpSyntaxTree.ParseText(Stubs, parseOptions, "Stubs.cs"),
				CSharpSyntaxTree.ParseText(source, parseOptions, "External.cs")
			},
			References,
			new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary, allowUnsafe: true, nullableContextOptions: NullableContextOptions.Disable));

		using var stream = new MemoryStream();
		var emit = compilation.Emit(stream);
		Assert.True(emit.Success, string.Join(Environment.NewLine, emit.Diagnostics.Where(x => x.Severity == DiagnosticSeverity.Error)));
		return MetadataReference.CreateFromImage(stream.ToArray());
	}

	private static (Generated Generated, string Source, Compilation Compilation) Build(string source, bool compile = true, bool warningsAsErrors = false)
	{
		return Build([source], compile, warningsAsErrors);
	}

	private static (Generated Generated, string Source, Compilation Compilation) Build(string[] sources, bool compile = true, bool warningsAsErrors = false)
	{
		var parseOptions = new CSharpParseOptions(LanguageVersion.Latest);
		var stubTree = CSharpSyntaxTree.ParseText(Stubs, parseOptions, "Stubs.cs");
		var trees = new List<SyntaxTree> { stubTree };
		for (var i = 0; i < sources.Length; i++)
		{
			trees.Add(CSharpSyntaxTree.ParseText(sources[i], parseOptions, "Test" + i + ".cs"));
		}
		var compilation = CSharpCompilation.Create(
			"Tests_" + Guid.NewGuid().ToString("N"),
			trees,
			References,
			new CSharpCompilationOptions(
				OutputKind.DynamicallyLinkedLibrary,
				generalDiagnosticOption: warningsAsErrors ? ReportDiagnostic.Error : ReportDiagnostic.Default,
				allowUnsafe: true,
				nullableContextOptions: NullableContextOptions.Disable,
				metadataImportOptions: MetadataImportOptions.All));

		var inputErrors = compilation.GetDiagnostics().Where(x => x.Severity == DiagnosticSeverity.Error).ToList();
		Assert.True(inputErrors.Count == 0, string.Join(Environment.NewLine, inputErrors));

		var driver = CSharpGeneratorDriver.Create(new IIncrementalGenerator[] { new FerriteLifecycleGenerator() });
		driver.RunGeneratorsAndUpdateCompilation(compilation, out var outputCompilation, out var generatorDiagnostics);

		Assert.Empty(generatorDiagnostics.Where(x => x.Severity == DiagnosticSeverity.Error));

		var generatedTrees = GeneratedTrees(outputCompilation);
		var generatedSource = string.Join("\n", generatedTrees.Select(x => x.ToString()));
		Assert.NotEmpty(generatedSource);

		if (!compile)
		{
			return (null!, generatedSource, outputCompilation);
		}

		using var stream = new MemoryStream();
		var emit = outputCompilation.Emit(stream);
		Assert.True(emit.Success, string.Join(Environment.NewLine, emit.Diagnostics.Where(x => x.Severity == DiagnosticSeverity.Error)));
		var assembly = Assembly.Load(stream.ToArray());
		assembly.GetType("Ferrite.Lifecycle.ScriptType")!.GetField("Diagnostics")!.SetValue(null, new List<string>());
		assembly.GetType("Ferrite.MonoBehaviour")!.GetField("StartCoroutineCalls")!.SetValue(null, 0);
		assembly.GetType("Ferrite.MonoBehaviour")!.GetField("StartedRoutines")!.SetValue(null, new List<object>());
		return (new Generated
		{
			Assembly = assembly,
			Source = generatedSource,
			Compilation = outputCompilation,
			GeneratorDiagnostics = generatorDiagnostics.ToArray(),
			GeneratedFiles = generatedTrees.Select(x => x.FilePath).ToArray()
		}, generatedSource, outputCompilation);
	}

	private static SyntaxTree[] GeneratedTrees(Compilation compilation)
	{
		return compilation.SyntaxTrees
			.Where(x => x.FilePath.Contains("FerriteLifecycle", StringComparison.Ordinal))
			.OrderBy(x => x.FilePath.EndsWith("FerriteLifecycleTables.g.cs", StringComparison.Ordinal) ? 0 : 1)
			.ThenBy(x => x.FilePath, StringComparer.Ordinal)
			.ToArray();
	}

	private static string GeneratedSource(Compilation compilation)
	{
		return string.Join("\n", GeneratedTrees(compilation).Select(x => x.ToString()));
	}

	private static List<string> Trace(Generated g)
	{
		return (List<string>)g.Type("Tests.Tracker").GetField("Log")!.GetValue(null)!;
	}

	private static List<string> Diagnostics(Generated g)
	{
		return (List<string>)g.Type("Ferrite.Lifecycle.ScriptType").GetField("Diagnostics")!.GetValue(null)!;
	}

	private static int StartCoroutineCalls(Generated g)
	{
		return (int)g.Type("Ferrite.MonoBehaviour").GetField("StartCoroutineCalls")!.GetValue(null)!;
	}

	private static void ResetRuntime(Generated g)
	{
		((List<string>)g.Type("Ferrite.Lifecycle.ScriptType").GetField("Diagnostics")!.GetValue(null)!).Clear();
		((List<object>)g.Type("Ferrite.MonoBehaviour").GetField("StartedRoutines")!.GetValue(null)!).Clear();
		g.Type("Ferrite.MonoBehaviour").GetField("StartCoroutineCalls")!.SetValue(null, 0);
		if (g.Assembly.GetType("Tests.Tracker") != null)
		{
			((List<string>)g.Type("Tests.Tracker").GetField("Log")!.GetValue(null)!).Clear();
		}
	}

	private static readonly Lock Lock = new();

	private static T WithGenerated<T>(string source, Func<Generated, T> action, bool warningsAsErrors = false)
	{
		return WithGenerated([source], action, warningsAsErrors);
	}

	private static T WithGenerated<T>(string[] sources, Func<Generated, T> action, bool warningsAsErrors = false)
	{
		lock (Lock)
		{
			var (generated, _, _) = Build(sources, warningsAsErrors: warningsAsErrors);
			return action(generated);
		}
	}

	[Fact]
	public void InvalidOverloadDoesNotHideValidCallbacks()
	{
		var source = """
			using System.Collections.Generic;
			using Ferrite;
			using Ferrite.Lifecycle;

			namespace Tests
			{
				public static class Tracker { public static List<string> Log = new List<string>(); }

				public class MyBehaviour : MonoBehaviour
				{
					public void Update(int ignored) { }
					public void Update() { Tracker.Log.Add("Update"); }
					public void Awake(string ignored) { }
					public void Awake() { Tracker.Log.Add("Awake"); }
					public void OnCollisionEnter(int wrong) { }
					public void OnCollisionEnter(Collision collision) { Tracker.Log.Add("Collision:" + collision.Id); }
				}
			}
			""";

		var result = WithGenerated(source, generated =>
		{
			var table = generated.Table("Tests.MyBehaviour")!;
			Assert.True((table.Messages & table.Flag("Update")) != 0);
			Assert.True((table.Messages & table.Flag("Awake")) != 0);
			Assert.True((table.Messages & table.Flag("OnCollisionEnter")) != 0);

			table.UpdateOne("Tests.MyBehaviour");
			table.InvokeMessage("Tests.MyBehaviour", "Awake");
			var collision = table.CreateInstance("Ferrite.Collision");
			collision.GetType().GetField("Id")!.SetValue(collision, 7);
			table.InvokeWith("Tests.MyBehaviour", "OnCollisionEnter", collision);
			var trace = Trace(generated);
			Assert.Equal(new[] { "Update", "Awake", "Collision:7" }, trace);
			return true;
		});

		Assert.True(result);
	}

	[Fact]
	public void LifecycleReturnTypesAreValidated()
	{
		var source = """
			using System;
			using System.Collections;
			using System.Collections.Generic;
			using Ferrite;
			using Ferrite.Lifecycle;

			namespace Tests
			{
				public static class Tracker { public static List<string> Log = new List<string>(); }

				public class Bad : MonoBehaviour
				{
					public int Start() => 1;
					public int FixedUpdate() => 1;
					public int Update() => 1;
					public int LateUpdate() => 1;
					public int Awake() => 1;
					public int OnCollisionEnter(Collision collision) => 1;
				}

				public class VoidStart : MonoBehaviour { public void Start() { Tracker.Log.Add("VoidStart"); } }
				public class RoutineStart : MonoBehaviour { public IEnumerator Start() { yield break; } }
				public class GenericRoutineStart : MonoBehaviour { public IEnumerator<int> Start() { yield break; } }
				public class CustomRoutineStart : MonoBehaviour { public CustomEnumerator Start() => new CustomEnumerator(); }
				public class CustomEnumerator : IEnumerator
				{
					public object Current => null;
					public bool MoveNext() => false;
					public void Reset() { }
				}
			}
			""";

		var result = WithGenerated(source, generated =>
		{
			var bad = generated.Table("Tests.Bad")!;
			Assert.Equal(0u, bad.Messages);

			var voidStart = generated.Table("Tests.VoidStart")!;
			Assert.True((voidStart.Messages & voidStart.Flag("Start")) != 0);
			Assert.True((voidStart.Messages & voidStart.Flag("StartRoutine")) == 0);

			var routine = generated.Table("Tests.RoutineStart")!;
			Assert.True((routine.Messages & routine.Flag("Start")) != 0);
			Assert.True((routine.Messages & routine.Flag("StartRoutine")) != 0);
			foreach (var typeName in new[] { "Tests.GenericRoutineStart", "Tests.CustomRoutineStart" })
			{
				var invalid = generated.Table(typeName)!;
				Assert.Equal(0u, invalid.Messages);
				Assert.Equal(generated.Reflection(typeName).Messages, invalid.Messages);
			}

			return true;
		});

		Assert.True(result);
	}

	[Fact]
	public void BaseClassCallbacksAreFlattenedForNonGenericAndGenericBases()
	{
		var source = """
			using System.Collections.Generic;
			using Ferrite;
			using Ferrite.Lifecycle;

			namespace Tests
			{
				public static class Tracker { public static List<string> Log = new List<string>(); }

				public class BaseBehaviour : MonoBehaviour
				{
					public void Awake() { Tracker.Log.Add("Base.Awake"); }
					public void Update() { Tracker.Log.Add("Base.Update"); }
				}

				public class MidBehaviour : BaseBehaviour { }

				public class GenericBase<T> : MonoBehaviour
				{
					public void OnEnable() { Tracker.Log.Add("Generic.OnEnable"); }
				}

				public class DerivedGeneric : GenericBase<int> { }
			}
			""";

		var result = WithGenerated(source, generated =>
		{
			var mid = generated.Table("Tests.MidBehaviour")!;
			Assert.True((mid.Messages & mid.Flag("Update")) != 0);
			Assert.True((mid.Messages & mid.Flag("Awake")) != 0);
			mid.UpdateOne("Tests.MidBehaviour");
			mid.InvokeMessage("Tests.MidBehaviour", "Awake");
			var trace = Trace(generated);
			Assert.Contains("Base.Update", trace);
			Assert.Contains("Base.Awake", trace);

			var derived = generated.Table("Tests.DerivedGeneric")!;
			Assert.True((derived.Messages & derived.Flag("OnEnable")) != 0);
			derived.InvokeMessage("Tests.DerivedGeneric", "OnEnable");
			Assert.Contains("Generic.OnEnable", trace);
			return true;
		});

		Assert.True(result);
	}

	[Fact]
	public void CollisionCallbacksValidateParameterTypesAndSupportZeroArguments()
	{
		var source = """
			using System.Collections.Generic;
			using Ferrite;
			using Ferrite.Lifecycle;

			namespace Tests
			{
				public static class Tracker { public static List<string> Log = new List<string>(); }

				public class Events : MonoBehaviour
				{
					public void OnCollisionEnter(string wrong) { }
					public void OnCollisionStay(Collision collision) { Tracker.Log.Add("Stay:" + collision.Id); }
					public void OnCollisionExit() { Tracker.Log.Add("Exit"); }
					public void OnTriggerEnter(Collider collider) { Tracker.Log.Add("Trigger:" + collider.Id); }
					public void OnTriggerStay(int wrong) { }
					public void OnJointBreak(string wrong) { }
					public void OnJointBreak(float force) { Tracker.Log.Add("Joint:" + force.ToString(System.Globalization.CultureInfo.InvariantCulture)); }
				}
			}
			""";

		var result = WithGenerated(source, generated =>
		{
			var table = generated.Table("Tests.Events")!;
			Assert.True((table.Messages & table.Flag("OnCollisionEnter")) == 0);
			Assert.True((table.Messages & table.Flag("OnCollisionStay")) != 0);
			Assert.True((table.Messages & table.Flag("OnCollisionExit")) != 0);
			Assert.True((table.Messages & table.Flag("OnTriggerEnter")) != 0);
			Assert.True((table.Messages & table.Flag("OnTriggerStay")) == 0);
			Assert.True((table.Messages & table.Flag("OnJointBreak")) != 0);

			var collision = table.CreateInstance("Ferrite.Collision");
			collision.GetType().GetField("Id")!.SetValue(collision, 5);
			var collider = table.CreateInstance("Ferrite.Collider");
			collider.GetType().GetField("Id")!.SetValue(collider, 6);
			table.InvokeWith("Tests.Events", "OnCollisionStay", collision);
			table.InvokeWith("Tests.Events", "OnCollisionExit", null);
			table.InvokeWith("Tests.Events", "OnTriggerEnter", collider);
			table.InvokeWith("Tests.Events", "OnJointBreak", 12.5f);
			var trace = Trace(generated);
			Assert.Equal(new[] { "Stay:5", "Exit", "Trigger:6", "Joint:12.5" }, trace);
			return true;
		});

		Assert.True(result);
	}

	[Fact]
	public void FlagOnlyCallbacksAreRecognized()
	{
		var source = """
			using System.Collections.Generic;
			using Ferrite;
			using Ferrite.Lifecycle;

			namespace Tests
			{
				public static class Tracker { public static List<string> Log = new List<string>(); }

				public class Flags : MonoBehaviour
				{
					public void OnAnimatorMove() { Tracker.Log.Add("Animator"); }
					public void OnBecameVisible() { Tracker.Log.Add("Visible"); }
					public void OnBecameInvisible() { Tracker.Log.Add("Invisible"); }
					public void OnApplicationFocus(bool focused) { Tracker.Log.Add("Focus:" + focused); }
				}
			}
			""";

		var result = WithGenerated(source, generated =>
		{
			var table = generated.Table("Tests.Flags")!;
			foreach (var flag in new[] { "OnAnimatorMove", "OnBecameVisible", "OnBecameInvisible", "OnApplicationFocus" })
			{
				Assert.True((table.Messages & table.Flag(flag)) != 0, flag);
			}

			Assert.True(table.SendMessage("Tests.Flags", "OnAnimatorMove", null));
			Assert.True(table.SendMessage("Tests.Flags", "OnBecameVisible", null));
			Assert.True(table.SendMessage("Tests.Flags", "OnBecameInvisible", null));
			Assert.True(table.SendMessage("Tests.Flags", "OnApplicationFocus", true));
			var trace = Trace(generated);
			Assert.Equal(new[] { "Animator", "Visible", "Invisible", "Focus:True" }, trace);
			return true;
		});

		Assert.True(result);
	}

	[Fact]
	public void FlagOnlyCallbacksRejectWrongSignaturesAndRespectHiding()
	{
		var source = """
			using Ferrite;
			using Ferrite.Lifecycle;

			namespace Tests
			{
				public class InvalidFocusParams : MonoBehaviour
				{
					public void OnApplicationFocus(string something, int value) { }
				}

				public class InvalidFocusZeroArgs : MonoBehaviour
				{
					public void OnApplicationFocus() { }
				}

				public class InvalidFocusReturn : MonoBehaviour
				{
					public int OnApplicationFocus(bool focused) => 0;
				}

				public class InvalidVisibleParams : MonoBehaviour
				{
					public void OnBecameVisible(int value) { }
				}

				public class InvalidVisibleReturn : MonoBehaviour
				{
					public int OnBecameVisible() => 0;
				}

				public class InvalidAnimatorParams : MonoBehaviour
				{
					public void OnAnimatorMove(string value) { }
				}

				public class InvalidAnimatorReturn : MonoBehaviour
				{
					public int OnAnimatorMove() => 0;
				}

				public class BaseFocus : MonoBehaviour
				{
					public void OnApplicationFocus(bool focused) { }
				}

				public class DerivedInvalidFocus : BaseFocus
				{
					public void OnApplicationFocus(string wrong) { }
				}
			}
			""";

		var result = WithGenerated(source, generated =>
		{
			foreach (var typeName in new[] { "Tests.InvalidFocusParams", "Tests.InvalidFocusZeroArgs", "Tests.InvalidFocusReturn", "Tests.DerivedInvalidFocus" })
			{
				var table = generated.Table(typeName)!;
				Assert.True((table.Messages & table.Flag("OnApplicationFocus")) != 0, typeName);
				Assert.Equal(generated.Reflection(typeName).Messages, table.Messages);
			}

			foreach (var typeName in new[] { "Tests.InvalidVisibleParams", "Tests.InvalidVisibleReturn" })
			{
				var table = generated.Table(typeName)!;
				Assert.Equal(generated.Reflection(typeName).Messages, table.Messages);
				if (typeName == "Tests.InvalidVisibleParams")
				{
					Assert.True((table.Messages & table.Flag("OnBecameVisible")) == 0, typeName);
				}
				else
				{
					Assert.True((table.Messages & table.Flag("OnBecameVisible")) != 0, typeName);
				}
			}

			foreach (var typeName in new[] { "Tests.InvalidAnimatorParams", "Tests.InvalidAnimatorReturn" })
			{
				var table = generated.Table(typeName)!;
				Assert.Equal(generated.Reflection(typeName).Messages, table.Messages);
				if (typeName == "Tests.InvalidAnimatorParams")
				{
					Assert.True((table.Messages & table.Flag("OnAnimatorMove")) == 0, typeName);
				}
				else
				{
					Assert.True((table.Messages & table.Flag("OnAnimatorMove")) != 0, typeName);
				}
			}

			return true;
		});

		Assert.True(result);
	}

	[Fact]
	public void InvalidDerivedZeroArgumentMethodHidesValidBaseStart()
	{
		var source = """
			using Ferrite;
			using Ferrite.Lifecycle;

			namespace Tests
			{
				public class BaseStart : MonoBehaviour
				{
					public void Start() { }
				}

				public class DerivedHiddenStart : BaseStart
				{
					private int Start() => 1;
				}
			}
			""";

		var result = WithGenerated(source, generated =>
		{
			var table = generated.Table("Tests.DerivedHiddenStart")!;
			Assert.True((table.Messages & table.Flag("Start")) == 0);
			return true;
		});

		Assert.True(result);
	}

	[Fact]
	public void OverloadsAndNumericConversionsAreDispatched()
	{
		var source = """
			using System.Collections.Generic;
			using System.Globalization;
			using Ferrite;
			using Ferrite.Lifecycle;

			namespace Tests
			{
				public static class Tracker { public static List<string> Log = new List<string>(); }

				public class HitInfo { public int Damage; }
				public class BaseArg { }
				public class DerivedArg : BaseArg { }

				public class Overloads : MonoBehaviour
				{
					public void Hurt(float amount) { Tracker.Log.Add("float:" + amount.ToString(CultureInfo.InvariantCulture)); }
					public void Hurt(HitInfo info) { Tracker.Log.Add("hit:" + info.Damage); }
					public void Choose(BaseArg value) { Tracker.Log.Add("base"); }
					public void Choose(DerivedArg value) { Tracker.Log.Add("derived"); }
					public void Zero() { Tracker.Log.Add("zero"); }
					public void Zero(int value) { Tracker.Log.Add("zero-int:" + value); }
					public void Many(int a, int b) { }
					public void Numeric(int value) { Tracker.Log.Add("int:" + value); }
				}
			}
			""";

		var result = WithGenerated(source, generated =>
		{
			var table = generated.Table("Tests.Overloads")!;
			var hit = (Activator.CreateInstance(generated.Type("Tests.HitInfo"))!);
			hit.GetType().GetField("Damage")!.SetValue(hit, 7);
			var derivedArg = Activator.CreateInstance(generated.Type("Tests.DerivedArg"))!;

			Assert.True(table.Send("Tests.Overloads", "Hurt", 1.5f, out var called));
			Assert.True(called);
			Assert.True(table.Send("Tests.Overloads", "Hurt", hit, out called));
			Assert.False(called);
			Assert.True(table.Send("Tests.Overloads", "Hurt", "wrong", out called));
			Assert.False(called);
			Assert.True(table.Send("Tests.Overloads", "Choose", derivedArg, out called));
			Assert.True(called);
			Assert.True(table.Send("Tests.Overloads", "Zero", 4, out called));
			Assert.True(called);
			Assert.True(table.Send("Tests.Overloads", "Zero", "not-an-int", out called));
			Assert.True(called);

			Assert.True(table.SendMessage("Tests.Overloads", "Hurt", 2));
			Assert.True(table.SendMessage("Tests.Overloads", "Hurt", 2.75));
			Assert.True(table.SendMessage("Tests.Overloads", "Hurt", hit));
			Assert.True(table.SendMessage("Tests.Overloads", "Hurt", "wrong"));
			Assert.True(table.SendMessage("Tests.Overloads", "Many", 1));
			Assert.True(table.SendMessage("Tests.Overloads", "Hurt", null));
			Assert.True(table.SendMessage("Tests.Overloads", "Numeric", 2.75));
			Assert.True(table.SendMessage("Tests.Overloads", "Numeric", 3.9f));
			Assert.True(table.SendMessage("Tests.Overloads", "Numeric", (byte)4));
			Assert.True(table.SendMessage("Tests.Overloads", "Numeric", 5));

			var trace = Trace(generated);
			Assert.Equal(new[]
			{
				"float:1.5",
				"base",
				"zero",
				"zero",
				"float:2",
				"float:2.75",
				"hit:7",
				"int:2",
				"int:3",
				"int:4",
				"int:5"
			}, trace);
			var diagnostics = Diagnostics(generated);
			Assert.Contains("notfound:Hurt", diagnostics);
			Assert.Contains("count:Many:1:2", diagnostics);
			Assert.Contains("count:Hurt:0:1", diagnostics);
			return true;
		});

		Assert.True(result);
	}

	[Fact]
	public void PrivateAndGenericTypesAreSkippedWithoutCompileErrors()
	{
		var source = """
			using Ferrite;
			using Ferrite.Lifecycle;

			namespace Tests
			{
				public class Container
				{
					private class Hidden : MonoBehaviour
					{
						public void Update() { }
					}
				}

				public class Generic<T> : MonoBehaviour
				{
					public void Update() { }
				}

				public class Visible : MonoBehaviour
				{
					public void Update() { }
				}
			}
			""";

		var (generated, sourceText, _) = Build(source);
		Assert.NotNull(generated.Table("Tests.Visible"));
		Assert.Null(generated.Table("Tests.Container"));
		Assert.Null(generated.Table("Tests.Generic`1"));
		Assert.DoesNotContain("Hidden", sourceText);
		Assert.DoesNotContain("Generic`1", sourceText);
	}

	[Fact]
	public void GenericBaseWithPrivateCallbacksAndConstraintsWorks()
	{
		var source = """
			using System.Collections.Generic;
			using Ferrite;
			using Ferrite.Lifecycle;

			namespace Tests
			{
				public static class Tracker { public static List<string> Log = new List<string>(); }

				public class ConstrainedBase<T> : MonoBehaviour where T : class, new()
				{
					private void OnEnable() { Tracker.Log.Add("Constrained.OnEnable:" + typeof(T).Name); }
					private void Execute(T value) { Tracker.Log.Add("Constrained.Execute:" + typeof(T).Name); }
				}

				public class DerivedConstrained : ConstrainedBase<DerivedArg> { }
				public class DerivedArg { }
			}
			""";

		var result = WithGenerated(source, generated =>
		{
			var table = generated.Table("Tests.DerivedConstrained")!;
			Assert.True((table.Messages & table.Flag("OnEnable")) != 0);
			table.InvokeMessage("Tests.DerivedConstrained", "OnEnable");
			Assert.Contains("Constrained.OnEnable:DerivedArg", Trace(generated));
			Assert.True(table.SendMessage("Tests.DerivedConstrained", "Execute", table.CreateInstance("Tests.DerivedArg")));
			Assert.Contains("Constrained.Execute:DerivedArg", Trace(generated));
			return true;
		});

		Assert.True(result);
	}

	[Fact]
	public void InvalidBaseHidingMatchesEngineReflection()
	{
		var source = """
			using System.Collections.Generic;
			using Ferrite;
			using Ferrite.Lifecycle;

			namespace Tests
			{
				public static class Tracker { public static List<string> Log = new List<string>(); }

				public class BaseHost : MonoBehaviour
				{
					public void Start() { Tracker.Log.Add("Base.Start"); }
					public void OnCollisionEnter(Collision collision) { Tracker.Log.Add("Base.Collision"); }
				}

				public class DerivedHost : BaseHost
				{
					public int Start() => 1;
					public void OnCollisionEnter(string wrong) { }
					public void Update(int ignored) { }
				}

				public class BaseWithUpdate : MonoBehaviour
				{
					public void Update() { Tracker.Log.Add("Base.Update"); }
				}

				public class DerivedWithInvalidOverload : BaseWithUpdate
				{
					public void Update(int ignored) { }
				}
			}
			""";

		var result = WithGenerated(source, generated =>
		{
			var derived = generated.Table("Tests.DerivedHost")!;
			Assert.True((derived.Messages & derived.Flag("Start")) == 0);
			Assert.True((derived.Messages & derived.Flag("OnCollisionEnter")) == 0);

			var overload = generated.Table("Tests.DerivedWithInvalidOverload")!;
			Assert.True((overload.Messages & overload.Flag("Update")) != 0);
			overload.UpdateOne("Tests.DerivedWithInvalidOverload");
			Assert.Contains("Base.Update", Trace(generated));
			return true;
		});

		Assert.True(result);
	}

	[Fact]
	public void UnsafeAndRefLikeSignaturesAreSkippedWithoutBreakingGeneration()
	{
		var source = """
			using System;
			using Ferrite;
			using Ferrite.Lifecycle;

			namespace Tests
			{
				public class UnsafeHost : MonoBehaviour
				{
					public unsafe void Awake(int* value) { }
					public void OnEnable(Span<int> value) { }
					public void Start(ref int value) { }
					public void Update() { }
				}

				public class NormalHost : MonoBehaviour
				{
					public void Update() { }
				}
			}
			""";

		var result = WithGenerated(source, generated =>
		{
			Assert.Null(generated.Table("Tests.UnsafeHost"));
			Assert.NotNull(generated.Table("Tests.NormalHost"));
			Assert.DoesNotContain("int*", generated.Source);
			Assert.DoesNotContain("Span<", generated.Source);
			return true;
		});

		Assert.True(result);
	}

	[Fact]
	public void StartRoutineIsUsedBySendMessage()
	{
		var source = """
			using System.Collections;
			using System.Collections.Generic;
			using Ferrite;
			using Ferrite.Lifecycle;

			namespace Tests
			{
				public static class Tracker { public static List<string> Log = new List<string>(); }

				public class Routine : MonoBehaviour
				{
					public IEnumerator Start() { yield break; }
					public IEnumerator Other() { yield break; }
				}
			}
			""";

		var result = WithGenerated(source, generated =>
		{
			var table = generated.Table("Tests.Routine")!;
			Assert.True(table.Send("Tests.Routine", "Start", null, out var called));
			Assert.True(called);
			Assert.Equal(0, StartCoroutineCalls(generated));
			Assert.True(table.SendMessage("Tests.Routine", "Start", null));
			Assert.True(table.SendMessage("Tests.Routine", "Other", null));
			Assert.Equal(2, StartCoroutineCalls(generated));
			return true;
		});

		Assert.True(result);
	}

	[Fact]
	public void ConstructedGenericBaseParametersAreSubstituted()
	{
		var source = """
			using System.Collections.Generic;
			using Ferrite;
			using Ferrite.Lifecycle;

			namespace Tests
			{
				public static class Tracker { public static List<string> Log = new List<string>(); }

				public class GenericBase<T> : MonoBehaviour
				{
					public void Execute(T value) { Tracker.Log.Add("execute:" + value); }
				}

				public class DerivedGeneric : GenericBase<int> { }
			}
			""";

		var result = WithGenerated(source, generated =>
		{
			var table = generated.Table("Tests.DerivedGeneric")!;
			Assert.True(table.SendMessage("Tests.DerivedGeneric", "Execute", 7));
			Assert.Contains("execute:7", Trace(generated));
			return true;
		});

		Assert.True(result);
	}

	[Fact]
	public void NumericConversionMatrixMatchesReflection()
	{
		var source = """
			using System.Collections.Generic;
			using Ferrite;
			using Ferrite.Lifecycle;

			namespace Tests
			{
				public static class Tracker { public static List<string> Log = new List<string>(); }

				public class NumericMatrix : MonoBehaviour
				{
					public void ToChar(char value) { Tracker.Log.Add("char"); }
					public void ToSByte(sbyte value) { Tracker.Log.Add("sbyte"); }
					public void ToByte(byte value) { Tracker.Log.Add("byte"); }
					public void ToShort(short value) { Tracker.Log.Add("short"); }
					public void ToUShort(ushort value) { Tracker.Log.Add("ushort"); }
					public void ToInt(int value) { Tracker.Log.Add("int"); }
					public void ToUInt(uint value) { Tracker.Log.Add("uint"); }
					public void ToLong(long value) { Tracker.Log.Add("long"); }
					public void ToULong(ulong value) { Tracker.Log.Add("ulong"); }
					public void ToFloat(float value) { Tracker.Log.Add("float"); }
					public void ToDouble(double value) { Tracker.Log.Add("double"); }
				}
			}
			""";

		var result = WithGenerated(source, generated =>
		{
			var table = generated.Table("Tests.NumericMatrix")!;
			var tracker = generated.Type("Tests.Tracker");
			var log = (List<string>)tracker.GetField("Log")!.GetValue(null)!;
			var targets = new[]
			{
				("ToChar", "char"),
				("ToSByte", "sbyte"),
				("ToByte", "byte"),
				("ToShort", "short"),
				("ToUShort", "ushort"),
				("ToInt", "int"),
				("ToUInt", "uint"),
				("ToLong", "long"),
				("ToULong", "ulong"),
				("ToFloat", "float"),
				("ToDouble", "double")
			};
			var cases = new (object Value, string[] Expected)[]
			{
				((sbyte)-1, new[] { "sbyte", "short", "int", "long", "float", "double" }),
				((byte)2, new[] { "char", "byte", "short", "ushort", "int", "uint", "long", "ulong", "float", "double" }),
				((short)-3, new[] { "short", "int", "long", "float", "double" }),
				((ushort)4, new[] { "char", "ushort", "int", "uint", "long", "ulong", "float", "double" }),
				(5, new[] { "int", "long", "float", "double" }),
				((uint)6, new[] { "uint", "long", "ulong", "float", "double" }),
				((long)-7, new[] { "long", "float", "double" }),
				((ulong)8, new[] { "ulong", "float", "double" }),
				('A', new[] { "char", "ushort", "int", "uint", "long", "ulong", "float", "double" }),
				(9.5f, new[] { "int", "float", "double" }),
				(10.5, new[] { "int", "float", "double" })
			};

			foreach (var (value, expected) in cases)
			{
				log.Clear();
				foreach (var target in targets)
				{
					Assert.True(table.SendMessage("Tests.NumericMatrix", target.Item1, value));
				}

				Assert.Equal(expected, log.ToArray());
			}

			return true;
		});

		Assert.True(result);
	}

	[Fact]
	public void AmbiguousNumericAndInterfaceOverloadsAreDeterministic()
	{
		var source = """
			using System.Collections.Generic;
			using Ferrite;
			using Ferrite.Lifecycle;

			namespace Tests
			{
				public static class Tracker { public static List<string> Log = new List<string>(); }

				public interface IBase { }
				public interface IDerived : IBase { }
				public class Impl : IDerived { }

				public class OverloadTarget : MonoBehaviour
				{
					public void Numeric(long value) { Tracker.Log.Add("long"); }
					public void Numeric(double value) { Tracker.Log.Add("double"); }
					public void Interface(IBase value) { Tracker.Log.Add("base"); }
					public void Interface(IDerived value) { Tracker.Log.Add("derived"); }
				}
			}
			""";

		var result = WithGenerated(source, generated =>
		{
			var table = generated.Table("Tests.OverloadTarget")!;
			Assert.True(table.SendMessage("Tests.OverloadTarget", "Numeric", 5));
			Assert.Equal(new[] { "long" }, Trace(generated));

			var tracker = generated.Type("Tests.Tracker");
			((List<string>)tracker.GetField("Log")!.GetValue(null)!).Clear();
			var value = Activator.CreateInstance(generated.Type("Tests.Impl"))!;
			Assert.True(table.SendMessage("Tests.OverloadTarget", "Interface", value));
			Assert.Equal(new[] { "derived" }, Trace(generated));
			return true;
		});

		Assert.True(result);
	}

	[Fact]
	public void CanCreateMatchesReflectionForAllConstructorAccessibilities()
	{
		var source = """
			using Ferrite;
			using Ferrite.Lifecycle;

			namespace Tests
			{
				public class PublicCtor : MonoBehaviour
				{
					public PublicCtor() { }
				}

				public class InternalCtor : MonoBehaviour
				{
					internal InternalCtor() { }
				}

				public class ProtectedCtor : MonoBehaviour
				{
					protected ProtectedCtor() { }
				}

				public class ProtectedInternalCtor : MonoBehaviour
				{
					protected internal ProtectedInternalCtor() { }
				}

				public class PrivateProtectedCtor : MonoBehaviour
				{
					private protected PrivateProtectedCtor() { }
				}

				public class PrivateCtor : MonoBehaviour
				{
					private PrivateCtor() { }
				}

				public class ParameterizedCtor : MonoBehaviour
				{
					public ParameterizedCtor(int value) { }
				}

				public abstract class AbstractCtor : MonoBehaviour
				{
					protected AbstractCtor() { }
				}
			}
			""";

		var result = WithGenerated(source, generated =>
		{
			foreach (var typeName in new[]
			{
				"Tests.PublicCtor",
				"Tests.InternalCtor",
				"Tests.ProtectedCtor",
				"Tests.ProtectedInternalCtor",
				"Tests.PrivateProtectedCtor",
				"Tests.PrivateCtor"
			})
			{
				var table = generated.Table(typeName)!;
				var reflection = generated.Reflection(typeName);
				Assert.True(table.CanCreate, typeName);
				Assert.Equal(reflection.CanCreate, table.CanCreate);
				Assert.IsType(generated.Type(typeName), table.Create());
			}

			foreach (var typeName in new[] { "Tests.ParameterizedCtor", "Tests.AbstractCtor" })
			{
				var table = generated.Table(typeName)!;
				Assert.False(table.CanCreate, typeName);
				Assert.Equal(generated.Reflection(typeName).CanCreate, table.CanCreate);
			}

			return true;
		});

		Assert.True(result);
	}

	[Fact]
	public void NestedGenericBaseParametersAreSubstituted()
	{
		var source = """
			using System.Collections.Generic;
			using Ferrite;
			using Ferrite.Lifecycle;

			namespace Tests
			{
				public static class Tracker { public static List<string> Log = new List<string>(); }

				public class Outer<T>
				{
					public class GenericBase<U> : MonoBehaviour
					{
						public void Execute(U value) { Tracker.Log.Add("execute:" + value); }
					}
				}

				public class DerivedNested : Outer<int>.GenericBase<string> { }
			}
			""";

		var result = WithGenerated(source, generated =>
		{
			var table = generated.Table("Tests.DerivedNested")!;
			Assert.True(table.SendMessage("Tests.DerivedNested", "Execute", "ok"));
			Assert.Contains("execute:ok", Trace(generated));
			return true;
		});

		Assert.True(result);
	}

	[Fact]
	public void NestedNonGenericBaseInsideGenericOuterIsSubstituted()
	{
		var source = """
			using System.Collections.Generic;
			using Ferrite;
			using Ferrite.Lifecycle;

			namespace Tests
			{
				public static class Tracker { public static List<string> Log = new List<string>(); }

				public class Outer<T>
				{
					public class Base : MonoBehaviour
					{
						public void Execute(T value) { Tracker.Log.Add("execute:" + value); }
					}
				}

				public class DerivedNestedNonGeneric : Outer<int>.Base { }
			}
			""";

		var result = WithGenerated(source, generated =>
		{
			var table = generated.Table("Tests.DerivedNestedNonGeneric")!;
			Assert.True(table.SendMessage("Tests.DerivedNestedNonGeneric", "Execute", 7));
			Assert.Contains("execute:7", Trace(generated));
			return true;
		});

		Assert.True(result);
	}

	[Fact]
	public void TypeWithOnlyMultiArgumentMethodsStillGetsSendMessage()
	{
		var source = """
			using Ferrite;
			using Ferrite.Lifecycle;

			namespace Tests
			{
				public class MultiOnly : MonoBehaviour
				{
					public void Many(int a, int b) { }
				}
			}
			""";

		var result = WithGenerated(source, generated =>
		{
			var table = generated.Table("Tests.MultiOnly")!;
			Assert.True(table.SendMessage("Tests.MultiOnly", "Many", new object[] { 1, 2 }));
			Assert.Contains("count:Many:1:2", Diagnostics(generated));
			return true;
		});

		Assert.True(result);
	}
}
