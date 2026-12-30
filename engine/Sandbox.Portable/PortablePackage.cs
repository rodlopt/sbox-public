using Sandbox.DataModel;

namespace Sandbox.Portable;

/// <summary>
/// The game as the engine asks about it, by what its project file says.
/// </summary>
internal sealed class PortablePackage : Package
{
	readonly ProjectConfig config;

	public PortablePackage( ProjectConfig config )
	{
		this.config = config;
		(Org, Ident, Title, TypeName) = (new Organization { Ident = config.Org, Title = config.OrgTitle ?? config.Org }, config.Ident, config.Title, "game");
	}

	public override T GetMeta<T>( string keyName, T defaultValue = default ) => config.GetMetaOrDefault( keyName, defaultValue );
}
