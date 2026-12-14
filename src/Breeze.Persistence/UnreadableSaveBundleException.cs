using System;

namespace Breeze.Persistence {

  /// <summary>
  /// Thrown when a save bundle can't be read into entities: a date that isn't one, a number too large
  /// for its property, an unknown entity type, or JSON that isn't a save bundle at all.
  /// </summary>
  /// <remarks>
  /// The request is at fault, not the server, so <c>GlobalExceptionFilter</c> answers 400 Bad Request
  /// with <see cref="ProblemTypeUri"/> as the RFC 9457 <c>type</c>. Nothing has been saved, and none
  /// of the save hooks has run. <see cref="Exception.InnerException"/> says what couldn't be read.
  /// </remarks>
  public class UnreadableSaveBundleException : Exception {

    /// <summary> The RFC 9457 problem type for a save bundle that can't be read. </summary>
    public const string ProblemTypeUri = "https://breeze.github.io/problems/unreadable-save-bundle";

    /// <summary> Create from the exception that reading the bundle threw. </summary>
    /// <param name="innerException">What couldn't be read, usually a Newtonsoft.Json exception.</param>
    public UnreadableSaveBundleException(Exception innerException)
      : base("The save bundle could not be read.", innerException) { }
  }
}
