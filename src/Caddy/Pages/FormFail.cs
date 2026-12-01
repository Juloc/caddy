using Base.Core;
using Base.Ui;

namespace Caddy.Pages;

/// <summary>The answer of a form's post to the error of a service: an error that names fields shows the form again at them, a refusal that names none (a conflict, a wrong state) shows at the top of the form (<c>PageResult.Again</c>, in the words of <c>err.&lt;code&gt;</c>), anything else (not found, no right, a failure) ends the request.</summary>
internal static class FormFail
{
    public static PageResult Of(Error error) =>
        error.Fields is { Count: > 0 } ? PageResult.ShowAgain(error)
        : error.Kind is ErrorKind.Invalid or ErrorKind.Conflict ? PageResult.Again(error)
        : PageResult.Fail(error);
}
