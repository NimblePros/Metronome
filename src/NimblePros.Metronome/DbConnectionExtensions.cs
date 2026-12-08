using System.Data.Common;
using Microsoft.AspNetCore.Http;

namespace NimblePros.Metronome;

public static class DbConnectionExtensions
{
  /// <summary>
  /// Wraps the connection so that every command run through it, by Dapper or by plain ADO.NET, is counted
  /// on the current request's <see cref="DbCallCounter"/>. <see cref="ServiceRegistrationExtensions.AddMetronome"/>
  /// must also be called, so that the current request can be found. Returns the connection unchanged if it
  /// is already wrapped.
  /// </summary>
  public static MetronomeDbConnection WithMetronome(this DbConnection connection) =>
    connection as MetronomeDbConnection ?? new MetronomeDbConnection(connection);

  /// <summary>
  /// Wraps the connection so that every command run through it is counted on the <see cref="DbCallCounter"/>
  /// of the request found through <paramref name="accessor"/>. Returns the connection unchanged if it is
  /// already wrapped, in which case it keeps the accessor it was wrapped with.
  /// </summary>
  public static MetronomeDbConnection WithMetronome(this DbConnection connection, IHttpContextAccessor accessor) =>
    connection as MetronomeDbConnection ?? new MetronomeDbConnection(connection, accessor);
}
