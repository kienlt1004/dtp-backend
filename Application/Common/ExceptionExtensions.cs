using System.Diagnostics;
using Domain.Common;
using Microsoft.EntityFrameworkCore;
using MySql.Data.MySqlClient;

namespace Application.Common;

public static class ExceptionExtensions
{
    public const string GenericMessage = "An unexpected error occurred. Please try again later.";

    /// <summary>Identifies the current request in an answer and in the log.</summary>
    public static string? CurrentTraceId => Activity.Current?.Id;

    /// <summary>
    /// The error to tell the client about, or null when the exception is unexpected and its text is internal. Rows that
    /// the database refused because of the request are included, because two parallel requests can both pass a check.
    /// </summary>
    public static BusinessException? AsBusinessError(this Exception exception) => exception switch
    {
        BusinessException business => business,
        DbUpdateException { InnerException: MySqlException { Number: (int)MySqlErrorCode.DuplicateKeyEntry } } =>
            new ConflictException("This already exists"),
        DbUpdateException { InnerException: MySqlException { Number: (int)MySqlErrorCode.NoReferencedRow2 } } =>
            new BadRequestException("The request refers to something that does not exist"),
        _ => null
    };

    /// <summary>
    /// For the log, instead of the exception: the message of MySQL repeats the refused value, for example an email address.
    /// </summary>
    public static int? GetDatabaseErrorNumber(this Exception exception) =>
        (exception.InnerException as MySqlException)?.Number;

    /// <summary>
    /// The only place that decides which status an exception gets. There is none for 401: clients may log out on it, so
    /// only the authentication itself answers with it.
    /// </summary>
    public static int GetStatusCode(this BusinessException? error) => error switch
    {
        NotFoundException => 404,
        ForbiddenException => 403,
        ConflictException => 409,
        not null => 400,
        null => 500
    };
}
