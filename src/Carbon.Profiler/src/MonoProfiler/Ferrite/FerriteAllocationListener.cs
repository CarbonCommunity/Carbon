#if FERRITE
using System;
using System.Collections.Generic;
using System.Diagnostics.Tracing;

/*
 *
 * Copyright (c) 2026 Carbon Community, under the GNU v3 license rights
 *
 */

namespace Carbon.Profiler;

/// <summary>
/// Allocations of one type over a recording, upscaled from the runtime's allocation samples.
/// </summary>
internal sealed class FerriteTypeAllocations
{
	public IntPtr TypeId;
	public string TypeName;
	public Type Type;
	public double Allocations;
	public double Bytes;
	public uint InstanceSize;
}

/// <summary>
/// Reads the runtime's allocation samples through an in-process EventPipe session (the AllocationSampled event, .NET 10+)
/// to stand in for the per-class allocation callback of Mono's profiler API.
/// </summary>
internal sealed class FerriteAllocationListener : EventListener
{
	private const string RuntimeProvider = "Microsoft-Windows-DotNETRuntime";
	private const EventKeywords AllocationSamplingKeyword = (EventKeywords)0x80000000000;
	private const int AllocationSampledEventId = 303;

	// The runtime picks each sample on a byte distance drawn around this mean
	private const double SamplingDistance = 100 * 1024;

	private static FerriteAllocationListener _instance;

	private readonly object _lock = new();
	private Dictionary<IntPtr, FerriteTypeAllocations> _types = new();
	private EventSource _runtime;
	private bool _wanted;
	private DateTime _since;

	public static ulong Samples;
	public static ulong Events;

	/// <summary>
	/// Why a recording got no allocation samples, when it got none.
	/// </summary>
	public static string Status => _instance == null ? "not created"
		: _instance._runtime == null ? $"the {RuntimeProvider} event source never appeared"
		: $"{Events:n0} runtime events ({string.Join(", ", _instance._seen)}), {Samples:n0} allocation samples";

	private readonly HashSet<string> _seen = new();

	public static void Begin()
	{
		_instance ??= new FerriteAllocationListener();
		_instance.Enable();
	}

	public static Dictionary<IntPtr, FerriteTypeAllocations> End()
	{
		return _instance?.Disable();
	}

	public static void Abort()
	{
		_instance?.Disable();
	}

	private void Enable()
	{
		lock (_lock)
		{
			_types.Clear();
			_since = DateTime.UtcNow;
			_wanted = true;
			Samples = 0;
			Events = 0;

			if (_runtime != null)
			{
				EnableEvents(_runtime, EventLevel.Verbose, AllocationSamplingKeyword);
			}
		}
	}

	private Dictionary<IntPtr, FerriteTypeAllocations> Disable()
	{
		lock (_lock)
		{
			_wanted = false;

			if (_runtime != null)
			{
				DisableEvents(_runtime);
			}

			var result = _types;
			_types = new Dictionary<IntPtr, FerriteTypeAllocations>();
			return result;
		}
	}

	// Runs from the base constructor, before this class' field initialisers did
	protected override void OnEventSourceCreated(EventSource eventSource)
	{
		if (eventSource.Name != RuntimeProvider)
		{
			return;
		}

		_runtime = eventSource;

		if (_lock != null)
		{
			lock (_lock)
			{
				if (_wanted)
				{
					EnableEvents(_runtime, EventLevel.Verbose, AllocationSamplingKeyword);
				}
			}
		}
	}

	protected override void OnEventWritten(EventWrittenEventArgs data)
	{
		Events++;

		lock (_seen)
		{
			_seen.Add($"{data.EventName}#{data.EventId}");
		}

		if (data.EventId != AllocationSampledEventId || data.Payload == null)
		{
			return;
		}

		var typeId = IntPtr.Zero;
		string typeName = null;
		ulong objectSize = 0;

		for (var i = 0; i < data.PayloadNames.Count; i++)
		{
			switch (data.PayloadNames[i])
			{
				case "TypeID":
					typeId = data.Payload[i] switch
					{
						IntPtr pointer => pointer,
						UIntPtr pointer => (IntPtr)(long)(ulong)pointer,
						ulong value => (IntPtr)(long)value,
						long value => (IntPtr)value,
						_ => IntPtr.Zero
					};
					break;

				case "TypeName":
					typeName = data.Payload[i] as string;
					break;

				case "ObjectSize":
					objectSize = data.Payload[i] is IConvertible size ? size.ToUInt64(null) : 0UL;
					break;
			}
		}

		if (typeId == IntPtr.Zero || objectSize == 0)
		{
			return;
		}

		// A sample stands for 1/p objects of its size, p being the chance that an object of that size is sampled
		var weight = 1d / (1d - Math.Exp(-(double)objectSize / SamplingDistance));

		lock (_lock)
		{
			if (!_wanted || data.TimeStamp.ToUniversalTime() < _since)
			{
				return;
			}

			if (!_types.TryGetValue(typeId, out var type))
			{
				_types[typeId] = type = new FerriteTypeAllocations
				{
					TypeId = typeId,
					TypeName = typeName,
					Type = Resolve(typeId)
				};
			}

			type.Allocations += weight;
			type.Bytes += weight * objectSize;
			type.InstanceSize = (uint)Math.Min(objectSize, uint.MaxValue);
			Samples++;
		}
	}

	// The type is alive: an instance was allocated just now
	private static Type Resolve(IntPtr typeId)
	{
		try
		{
			return Type.GetTypeFromHandle(RuntimeTypeHandle.FromIntPtr(typeId));
		}
		catch
		{
			return null;
		}
	}
}
#endif
