using Newtonsoft.Json;

namespace Carbon.Components;

/// <summary>A JSON file on disk, used by module configs and data.</summary>
public class JsonFile(string path)
{
	public string Path { get; } = System.IO.Path.GetFullPath(path);

	public JsonSerializerSettings Settings { get; set; } = new();

	public bool Exists()
	{
		return File.Exists(Path);
	}

	public T ReadObject<T>()
	{
		return JsonConvert.DeserializeObject<T>(File.ReadAllText(Path), Settings);
	}

	public void WriteObject(object value)
	{
		Directory.CreateDirectory(System.IO.Path.GetDirectoryName(Path));
		File.WriteAllText(Path, JsonConvert.SerializeObject(value, Formatting.Indented, Settings));
	}
}
