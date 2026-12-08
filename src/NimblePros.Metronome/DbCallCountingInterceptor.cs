using System.Data.Common;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore.Diagnostics;

namespace NimblePros.Metronome;

/// <summary>
/// Records each EF Core command on the current request's <see cref="DbCallCounter"/>. The counter is found
/// through the current <see cref="HttpContext"/> for each command, so one interceptor can be shared by
/// pooled contexts and contexts from a factory, whose options are built once and used by every request.
/// Commands run outside a request (hosted services, startup code) are not counted. Commands run on a connection
/// wrapped with <see cref="DbConnectionExtensions.WithMetronome(DbConnection, bool)"/> are already counted by the
/// wrapper, so they aren't counted again here.
/// </summary>
public class DbCallCountingInterceptor : DbCommandInterceptor
{
  private readonly IHttpContextAccessor _accessor;

  public DbCallCountingInterceptor(IHttpContextAccessor accessor)
  {
    _accessor = accessor;
  }

  private void RecordCall(DbCommand command, CommandExecutedEventData eventData)
  {
    if (command is not MetronomeDbCommand)
    {
      RecordCall(eventData.Duration);
    }
  }

  internal void RecordCall(TimeSpan duration) => DbCallRecorder.RecordCall(_accessor, duration);

  public override DbDataReader ReaderExecuted(
      DbCommand command,
      CommandExecutedEventData eventData,
      DbDataReader result)
  {
    RecordCall(command, eventData);
    return base.ReaderExecuted(command, eventData, result);
  }

  public override async ValueTask<DbDataReader> ReaderExecutedAsync(
      DbCommand command,
      CommandExecutedEventData eventData,
      DbDataReader result,
      CancellationToken cancellationToken = default)
  {
    RecordCall(command, eventData);
    return await base.ReaderExecutedAsync(command, eventData, result, cancellationToken);
  }

  public override int NonQueryExecuted(
      DbCommand command,
      CommandExecutedEventData eventData,
      int result)
  {
    RecordCall(command, eventData);
    return base.NonQueryExecuted(command, eventData, result);
  }

  public override async ValueTask<int> NonQueryExecutedAsync(
      DbCommand command,
      CommandExecutedEventData eventData,
      int result,
      CancellationToken cancellationToken = default)
  {
    RecordCall(command, eventData);
    return await base.NonQueryExecutedAsync(command, eventData, result, cancellationToken);
  }

  public override object? ScalarExecuted(
      DbCommand command,
      CommandExecutedEventData eventData,
      object? result)
  {
    RecordCall(command, eventData);
    return base.ScalarExecuted(command, eventData, result);
  }

  public override async ValueTask<object?> ScalarExecutedAsync(
      DbCommand command,
      CommandExecutedEventData eventData,
      object? result,
      CancellationToken cancellationToken = default)
  {
    RecordCall(command, eventData);
    return await base.ScalarExecutedAsync(command, eventData, result, cancellationToken);
  }
}
