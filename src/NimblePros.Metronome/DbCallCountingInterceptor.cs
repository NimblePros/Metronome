using System.Data.Common;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.DependencyInjection;

namespace NimblePros.Metronome;

/// <summary>
/// Records each EF Core command on the current request's <see cref="DbCallCounter"/>. The counter is found
/// through the current <see cref="HttpContext"/> for each command, so one interceptor can be shared by
/// pooled contexts and contexts from a factory, whose options are built once and used by every request.
/// Commands run outside a request (hosted services, startup code) are not counted.
/// </summary>
public class DbCallCountingInterceptor : DbCommandInterceptor
{
  private readonly IHttpContextAccessor _accessor;

  public DbCallCountingInterceptor(IHttpContextAccessor accessor)
  {
    _accessor = accessor;
  }

  private void RecordCall(CommandExecutedEventData eventData) => RecordCall(eventData.Duration);

  internal void RecordCall(TimeSpan duration)
  {
    try
    {
      _accessor.HttpContext?.RequestServices?.GetService<DbCallCounter>()?.RecordCall(duration);
    }
    catch (ObjectDisposedException)
    {
      // The command finished just after its request ended (for example, work the request started but
      // didn't await) and the request's services were disposed. The command already succeeded, so it
      // isn't counted rather than failing it.
    }
  }

  public override DbDataReader ReaderExecuted(
      DbCommand command,
      CommandExecutedEventData eventData,
      DbDataReader result)
  {
    RecordCall(eventData);
    return base.ReaderExecuted(command, eventData, result);
  }

  public override async ValueTask<DbDataReader> ReaderExecutedAsync(
      DbCommand command,
      CommandExecutedEventData eventData,
      DbDataReader result,
      CancellationToken cancellationToken = default)
  {
    RecordCall(eventData);
    return await base.ReaderExecutedAsync(command, eventData, result, cancellationToken);
  }

  public override int NonQueryExecuted(
      DbCommand command,
      CommandExecutedEventData eventData,
      int result)
  {
    RecordCall(eventData);
    return base.NonQueryExecuted(command, eventData, result);
  }

  public override async ValueTask<int> NonQueryExecutedAsync(
      DbCommand command,
      CommandExecutedEventData eventData,
      int result,
      CancellationToken cancellationToken = default)
  {
    RecordCall(eventData);
    return await base.NonQueryExecutedAsync(command, eventData, result, cancellationToken);
  }

  public override object? ScalarExecuted(
      DbCommand command,
      CommandExecutedEventData eventData,
      object? result)
  {
    RecordCall(eventData);
    return base.ScalarExecuted(command, eventData, result);
  }

  public override async ValueTask<object?> ScalarExecutedAsync(
      DbCommand command,
      CommandExecutedEventData eventData,
      object? result,
      CancellationToken cancellationToken = default)
  {
    RecordCall(eventData);
    return await base.ScalarExecutedAsync(command, eventData, result, cancellationToken);
  }
}
