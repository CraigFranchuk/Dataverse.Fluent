using System.Linq.Expressions;
using System.Reflection;
using System.Text.Json;
using System.Text.Json.Nodes;
using Dataverse.Fluent.Builders.Expressions;
using Dataverse.Fluent.Models;

namespace Dataverse.Fluent.Builders;

/// <summary>
/// Fluent builder for creating and managing Dataverse Annotations (Notes) with file attachments.
/// </summary>
/// <remarks>
/// <para>
/// This type is not thread-safe. Each instance should be used for a single operation and not shared across threads.
/// Terminal methods (<see cref="CreateAsync"/>, <see cref="UpdateAsync"/>, <see cref="DeleteAsync"/>,
/// <see cref="RetrieveAsync"/> and <see cref="DownloadFileAsync"/>) mark the builder as consumed; subsequent calls
/// throw <see cref="InvalidOperationException"/>.
/// </para>
/// <para>
/// Only what was set is sent: a field set to <see langword="null"/> is sent as null, which on an update clears it,
/// and a field never set is left out.
/// </para>
/// </remarks>
public sealed class AnnotationBuilder
{
    private readonly IDataverseTransport _client;
    private Guid? _annotationId;
    private Guid? _regardingObjectId;
    private string? _regardingEntityType;
    private string? _regardingEntitySet;
    private Dictionary<string, object>? _regardingAlternateKey;
    private string? _subject;
    private bool _subjectSet;
    private string? _noteText;
    private bool _noteTextSet;
    private FileChange _fileChange;
    private string? _fileName;
    private string? _mimeType;
    private byte[]? _fileBytes;
    private Stream? _fileStream;
    private bool _returnRepresentation;
    private SingleUseGuard _guard;

    private enum FileChange { None, Attach, Remove }

    internal AnnotationBuilder(IDataverseTransport client, Guid? annotationId = null)
    {
        _client = client ?? throw new ArgumentNullException(nameof(client));
        _annotationId = annotationId is { } given ? RecordId.ThrowIfEmpty(given, nameof(annotationId)) : null;
    }

    /// <summary>
    /// Specifies the record that this annotation is regarding (attached to).
    /// </summary>
    /// <param name="entityType">The logical name of the entity (e.g., "account", "contact")</param>
    /// <param name="entityId">The ID of the entity record</param>
    /// <param name="entitySet">The entity set name. When omitted it is the English plural of <paramref name="entityType"/>
    /// (e.g., "opportunity" becomes "opportunities"); pass it for tables whose entity set name differs.</param>
    /// <returns>Current AnnotationBuilder instance for chaining</returns>
    public AnnotationBuilder Regarding(string entityType, Guid entityId, string? entitySet = null)
    {
        _regardingEntityType = entityType ?? throw new ArgumentNullException(nameof(entityType));
        _regardingEntitySet = entitySet ?? Pluralize(entityType);
        _regardingObjectId = entityId;
        _regardingAlternateKey = null; // Clear alternate keys when using ID
        return this;
    }

    /// <summary>
    /// Specifies the record that this annotation is regarding (attached to) using a type parameter.
    /// </summary>
    /// <typeparam name="T">The entity type. Its logical name, which names the <c>objectid_{logicalname}</c> navigation
    /// property, comes from <see cref="DataverseEntityAttribute"/>;
    /// without one it is the lowercased type name, the convention FetchXML and bulk operations also follow. A type whose
    /// name is not the table's, such as <c>AccountDto</c>, then fails with HTTP 400 naming the undeclared property. The
    /// entity set name comes from <see cref="DataverseEntityAttribute"/> or <see cref="EntitySetAttribute"/>.</typeparam>
    /// <param name="entityId">The ID of the entity record</param>
    /// <returns>Current AnnotationBuilder instance for chaining</returns>
    /// <exception cref="InvalidOperationException">Thrown when the entity set name of <typeparamref name="T"/> cannot be resolved</exception>
    public AnnotationBuilder Regarding<T>(Guid entityId) where T : class
    {
        _regardingEntitySet = ODataPropertyNameCache.GetEntitySetName<T>();
        _regardingEntityType = InferEntityLogicalName<T>();
        _regardingObjectId = entityId;
        _regardingAlternateKey = null; // Clear alternate keys when using ID
        return this;
    }

    /// <summary>
    /// Specifies the record that this annotation is regarding (attached to) using an alternate key.
    /// </summary>
    /// <param name="entityType">The logical name of the entity (e.g., "account", "contact")</param>
    /// <param name="keyName">The logical name of the alternate key attribute</param>
    /// <param name="keyValue">The value of the alternate key</param>
    /// <param name="entitySet">The entity set name. When omitted it is the English plural of <paramref name="entityType"/>
    /// (e.g., "opportunity" becomes "opportunities"); pass it for tables whose entity set name differs.</param>
    /// <returns>Current AnnotationBuilder instance for chaining</returns>
    public AnnotationBuilder Regarding(string entityType, string keyName, object keyValue, string? entitySet = null)
    {
        _regardingEntityType = entityType ?? throw new ArgumentNullException(nameof(entityType));
        _regardingEntitySet = entitySet ?? Pluralize(entityType);
        _regardingObjectId = null; // Clear ID when using alternate key
        _regardingAlternateKey = new Dictionary<string, object> { [keyName] = keyValue };
        return this;
    }

    /// <summary>
    /// Specifies the record that this annotation is regarding (attached to) using an alternate key with strongly-typed expression.
    /// </summary>
    /// <typeparam name="T">The entity type. Its logical name, which names the <c>objectid_{logicalname}</c> navigation
    /// property, comes from <see cref="DataverseEntityAttribute"/>;
    /// without one it is the lowercased type name, the convention FetchXML and bulk operations also follow. A type whose
    /// name is not the table's, such as <c>AccountDto</c>, then fails with HTTP 400 naming the undeclared property. The
    /// entity set name comes from <see cref="DataverseEntityAttribute"/> or <see cref="EntitySetAttribute"/>.</typeparam>
    /// <typeparam name="TProperty">The property type</typeparam>
    /// <param name="propertyExpression">Expression pointing to the property (e.g., x => x.AccountNumber)</param>
    /// <param name="keyValue">The value of the alternate key</param>
    /// <returns>Current AnnotationBuilder instance for chaining</returns>
    /// <exception cref="InvalidOperationException">Thrown when the entity set name of <typeparamref name="T"/> cannot be resolved</exception>
    public AnnotationBuilder Regarding<T, TProperty>(Expression<Func<T, TProperty>> propertyExpression, TProperty keyValue) where T : class
    {
        ArgumentNullException.ThrowIfNull(propertyExpression);

        _regardingEntitySet = ODataPropertyNameCache.GetEntitySetName<T>();
        _regardingEntityType = InferEntityLogicalName<T>();
        _regardingObjectId = null; // Clear ID when using alternate key
        var logicalName = GetJsonPropertyName(propertyExpression);
        _regardingAlternateKey = new Dictionary<string, object> { [logicalName] = keyValue! };
        return this;
    }

    /// <summary>
    /// Adds an additional alternate key attribute for composite key scenarios.
    /// Must be called after Regarding() with an alternate key.
    /// </summary>
    /// <param name="keyName">The logical name of the alternate key attribute</param>
    /// <param name="keyValue">The value of the alternate key</param>
    /// <returns>Current AnnotationBuilder instance for chaining</returns>
    /// <exception cref="InvalidOperationException">Thrown when called before Regarding() with an alternate key</exception>
    public AnnotationBuilder WithAlternateKey(string keyName, object keyValue)
    {
        if (_regardingAlternateKey == null)
        {
            throw new InvalidOperationException(
                "WithAlternateKey() must be called after Regarding() with an alternate key. " +
                "Use Regarding(entityType, keyName, keyValue) or Regarding<T>(expression, keyValue) first.");
        }

        _regardingAlternateKey[keyName] = keyValue;
        return this;
    }

    /// <summary>
    /// Adds an additional alternate key attribute for composite key scenarios using strongly-typed expression.
    /// Must be called after Regarding() with an alternate key.
    /// </summary>
    /// <typeparam name="T">The entity type</typeparam>
    /// <typeparam name="TProperty">The property type</typeparam>
    /// <param name="propertyExpression">Expression pointing to the property (e.g., x => x.SecondaryKey)</param>
    /// <param name="keyValue">The value of the alternate key</param>
    /// <returns>Current AnnotationBuilder instance for chaining</returns>
    /// <exception cref="InvalidOperationException">Thrown when called before Regarding() with an alternate key</exception>
    public AnnotationBuilder WithAlternateKey<T, TProperty>(Expression<Func<T, TProperty>> propertyExpression, TProperty keyValue) where T : class
    {
        ArgumentNullException.ThrowIfNull(propertyExpression);

        if (_regardingAlternateKey == null)
        {
            throw new InvalidOperationException(
                "WithAlternateKey() must be called after Regarding() with an alternate key. " +
                "Use Regarding<T>(expression, keyValue) first.");
        }

        var logicalName = GetJsonPropertyName(propertyExpression);
        _regardingAlternateKey[logicalName] = keyValue!;
        return this;
    }

    /// <summary>
    /// Sets the annotation's ID: the note to retrieve, update, delete or download, or the ID a new note is created with.
    /// </summary>
    /// <param name="annotationId">The ID of the annotation</param>
    /// <returns>Current AnnotationBuilder instance for chaining</returns>
    public AnnotationBuilder WithId(Guid annotationId)
    {
        _annotationId = RecordId.ThrowIfEmpty(annotationId, nameof(annotationId));
        return this;
    }

    /// <summary>
    /// Sets the subject (title) of the annotation. <see langword="null"/> clears it on an update.
    /// </summary>
    /// <param name="subject">The subject text</param>
    /// <returns>Current AnnotationBuilder instance for chaining</returns>
    public AnnotationBuilder WithSubject(string? subject)
    {
        _subject = subject;
        _subjectSet = true;
        return this;
    }

    /// <summary>
    /// Sets the note text (description) of the annotation. <see langword="null"/> clears it on an update.
    /// </summary>
    /// <param name="noteText">The note text</param>
    /// <returns>Current AnnotationBuilder instance for chaining</returns>
    public AnnotationBuilder WithNoteText(string? noteText)
    {
        _noteText = noteText;
        _noteTextSet = true;
        return this;
    }

    /// <summary>
    /// Attaches a file to the annotation, replacing any attachment it has.
    /// </summary>
    /// <param name="fileName">The name of the file. A directory in it is dropped: <c>C:\docs\report.pdf</c> is sent as
    /// <c>report.pdf</c>.</param>
    /// <param name="content">The file content as a byte array. It may be empty.</param>
    /// <param name="mimeType">The MIME type of the file (optional, will be inferred from file extension if not provided)</param>
    /// <returns>Current AnnotationBuilder instance for chaining</returns>
    /// <exception cref="ArgumentException">Thrown when <paramref name="fileName"/> has no name once a directory is dropped</exception>
    public AnnotationBuilder WithFile(string fileName, byte[] content, string? mimeType = null)
    {
        ArgumentNullException.ThrowIfNull(content);
        SetFile(fileName, mimeType);
        _fileBytes = content;
        return this;
    }

    /// <summary>
    /// Attaches a file to the annotation from a stream, replacing any attachment it has.
    /// </summary>
    /// <remarks>
    /// The stream is read from its current position when the request is sent, by <see cref="CreateAsync"/> or
    /// <see cref="UpdateAsync"/>, so it must stay open until then. The builder does not dispose it.
    /// </remarks>
    /// <param name="fileName">The name of the file. A directory in it is dropped: <c>C:\docs\report.pdf</c> is sent as
    /// <c>report.pdf</c>.</param>
    /// <param name="content">The file content as a readable stream. It may be empty.</param>
    /// <param name="mimeType">The MIME type of the file (optional, will be inferred from file extension if not provided)</param>
    /// <returns>Current AnnotationBuilder instance for chaining</returns>
    /// <exception cref="ArgumentException">Thrown when <paramref name="fileName"/> has no name once a directory is dropped,
    /// or <paramref name="content"/> cannot be read</exception>
    public AnnotationBuilder WithFile(string fileName, Stream content, string? mimeType = null)
    {
        ArgumentNullException.ThrowIfNull(content);
        if (!content.CanRead)
            throw new ArgumentException("The stream cannot be read.", nameof(content));

        SetFile(fileName, mimeType);
        _fileStream = content;
        return this;
    }

    /// <summary>
    /// Removes the annotation's attachment: its content, file name and MIME type. Only an update can remove one.
    /// </summary>
    /// <returns>Current AnnotationBuilder instance for chaining</returns>
    public AnnotationBuilder WithoutFile()
    {
        _fileChange = FileChange.Remove;
        _fileName = null;
        _mimeType = null;
        _fileBytes = null;
        _fileStream = null;
        return this;
    }

    /// <summary>
    /// Requests the full annotation representation in the response of <see cref="CreateAsync"/>.
    /// <see cref="UpdateAsync"/> does not return the note and throws when this is set.
    /// </summary>
    /// <param name="returnIt">Whether to return the representation</param>
    /// <returns>Current AnnotationBuilder instance for chaining</returns>
    public AnnotationBuilder ReturnRepresentation(bool returnIt = true)
    {
        _returnRepresentation = returnIt;
        return this;
    }

    /// <summary>
    /// Creates a new annotation in Dataverse.
    /// </summary>
    /// <param name="ct">Cancellation token</param>
    /// <returns>The created annotation (if ReturnRepresentation was called), otherwise a minimal annotation with just the ID</returns>
    /// <exception cref="InvalidOperationException">Thrown when regarding object is not specified, or
    /// <see cref="WithoutFile"/> was called</exception>
    public async Task<Annotation> CreateAsync(CancellationToken ct = default)
    {
        _guard.ThrowIfUsed();

        if (string.IsNullOrEmpty(_regardingEntityType))
        {
            throw new InvalidOperationException("Must specify regarding object using Regarding() method.");
        }

        if (_regardingObjectId == null && (_regardingAlternateKey == null || _regardingAlternateKey.Count == 0))
        {
            throw new InvalidOperationException("Must specify regarding object ID or alternate key using Regarding() method.");
        }

        if (_fileChange == FileChange.Remove)
        {
            throw new InvalidOperationException("WithoutFile() removes the attachment of an existing note; a new note has none to remove.");
        }

        var payload = BuildPayload();
        if (_annotationId != null)
            payload["annotationid"] = _annotationId.Value;

        _guard.Use();
        await AddFileContentAsync(payload, ct).ConfigureAwait(false);

        var request = new DataverseRequest(HttpMethod.Post, "annotations") { Payload = payload };
        if (_returnRepresentation)
            request.Headers["Prefer"] = "return=representation";

        using var response = await RequestSender.SendAsync(_client, request, ct).ConfigureAwait(false);
        var body = await response.ReadJsonObjectAsync(ct).ConfigureAwait(false);
        var annotation = body.Count == 0 ? new Annotation() : JsonSerializer.Deserialize<Annotation>(body) ?? new Annotation();

        // Without a representation the body is empty and the new ID is only in the OData-EntityId header.
        if (annotation.AnnotationId == Guid.Empty && response.EntityId is { } id)
            annotation.AnnotationId = id;

        return annotation;
    }

    /// <summary>
    /// Updates an existing annotation in Dataverse: the fields that were set, the attachment, and with
    /// <c>Regarding()</c> the record the note is attached to.
    /// </summary>
    /// <param name="ct">Cancellation token</param>
    /// <returns>Task representing the asynchronous operation</returns>
    /// <exception cref="InvalidOperationException">Thrown when annotation ID is not set, nothing was set to change, or
    /// <see cref="ReturnRepresentation"/> was requested</exception>
    public async Task UpdateAsync(CancellationToken ct = default)
    {
        _guard.ThrowIfUsed();

        if (_annotationId == null)
        {
            throw new InvalidOperationException("AnnotationId must be set for update operations. Use WithId() method.");
        }

        if (_returnRepresentation)
        {
            throw new InvalidOperationException("UpdateAsync() does not return the note. Use RetrieveAsync() on a new builder to read it.");
        }

        if (!_subjectSet && !_noteTextSet && _fileChange == FileChange.None && _regardingEntityType == null)
        {
            throw new InvalidOperationException(
                "Nothing to update. Use WithSubject(), WithNoteText(), WithFile(), WithoutFile() or Regarding() first.");
        }

        var payload = BuildPayload();
        _guard.Use();
        await AddFileContentAsync(payload, ct).ConfigureAwait(false);

        // If-Match: * makes the PATCH update-only; without it Dataverse would create a new
        // annotation when the ID does not exist.
        await RequestSender.ExecuteJsonAsync(
            _client,
            HttpMethod.Patch,
            $"annotations({_annotationId})",
            payload,
            new Dictionary<string, string> { ["If-Match"] = "*" },
            ct
        ).ConfigureAwait(false);
    }

    /// <summary>
    /// Deletes the annotation specified by WithId(). An annotation that is already gone is a success: when Dataverse
    /// answers 404 "does not exist", the call completes without an exception.
    /// </summary>
    /// <param name="ct">Cancellation token</param>
    /// <returns>Task representing the asynchronous operation</returns>
    /// <exception cref="InvalidOperationException">Thrown when annotation ID is not set</exception>
    public async Task DeleteAsync(CancellationToken ct = default)
    {
        _guard.ThrowIfUsed();

        if (_annotationId == null)
        {
            throw new InvalidOperationException("AnnotationId must be set for delete operations. Use WithId() method.");
        }

        _guard.Use();
        await RequestSender.DeleteRecordAsync(
            _client, new DataverseRequest(HttpMethod.Delete, $"annotations({_annotationId})"), ct).ConfigureAwait(false);
    }

    /// <summary>
    /// Retrieves the annotation specified by WithId().
    /// </summary>
    /// <param name="ct">Cancellation token</param>
    /// <returns>The annotation record</returns>
    /// <exception cref="InvalidOperationException">Thrown when annotation ID is not set</exception>
    public async Task<Annotation> RetrieveAsync(CancellationToken ct = default)
    {
        _guard.ThrowIfUsed();

        if (_annotationId == null)
        {
            throw new InvalidOperationException("AnnotationId must be set for retrieve operations. Use WithId() method.");
        }

        _guard.Use();
        var response = await RequestSender.ExecuteJsonAsync(
            _client,
            HttpMethod.Get,
            $"annotations({_annotationId})?$select=annotationid,subject,notetext,filename,mimetype,documentbody,filesize,isdocument,createdon,modifiedon,_objectid_value,objecttypecode",
            payload: null,
            headers: null,
            ct
        ).ConfigureAwait(false);

        return JsonSerializer.Deserialize<Annotation>(response.ToJsonString())
               ?? new Annotation();
    }

    /// <summary>
    /// Downloads the attachment of the annotation specified by WithId().
    /// </summary>
    /// <param name="ct">Cancellation token</param>
    /// <returns>The file name, MIME type and content of the attachment, or <see langword="null"/> when the note has no
    /// attachment. An empty file has empty content.</returns>
    /// <exception cref="InvalidOperationException">Thrown when annotation ID is not set</exception>
    public async Task<(string FileName, string MimeType, byte[] Content)?> DownloadFileAsync(CancellationToken ct = default)
    {
        _guard.ThrowIfUsed();

        if (_annotationId == null)
        {
            throw new InvalidOperationException("AnnotationId must be set for download operations. Use WithId() method.");
        }

        _guard.Use();
        var response = await RequestSender.ExecuteJsonAsync(
            _client,
            HttpMethod.Get,
            $"annotations({_annotationId})?$select=filename,mimetype,documentbody",
            payload: null,
            headers: null,
            ct
        ).ConfigureAwait(false);

        // Dataverse keeps the name of an empty file but no body, and clears both when an attachment is removed.
        var fileName = response["filename"]?.GetValue<string>();
        var base64Content = response["documentbody"]?.GetValue<string>();
        if (fileName == null && base64Content == null)
            return null;

        var mimeType = response["mimetype"]?.GetValue<string>() ?? "application/octet-stream";
        var content = base64Content == null ? [] : Convert.FromBase64String(base64Content);
        return (fileName ?? string.Empty, mimeType, content);
    }

    private void SetFile(string fileName, string? mimeType)
    {
        ArgumentNullException.ThrowIfNull(fileName);

        // Dataverse does not reject a path: it drops the separators and keeps the rest ("C:\temp\x.txt" became "Ctempx.txt").
        var name = fileName[(fileName.LastIndexOfAny(['/', '\\']) + 1)..];
        if (string.IsNullOrWhiteSpace(name))
            throw new ArgumentException("The file name is empty. An attachment needs a name.", nameof(fileName));

        _fileChange = FileChange.Attach;
        _fileName = name;
        _mimeType = mimeType ?? InferMimeType(name);
        _fileBytes = null;
        _fileStream = null;
    }

    // The fields that were set, but for an attachment's content, which AddFileContentAsync reads once the builder is
    // used. The ID is added by CreateAsync; an update names it in the URL.
    private JsonObject BuildPayload()
    {
        var payload = new JsonObject();

        if (_regardingEntityType != null)
        {
            var target = _regardingAlternateKey is { Count: > 0 }
                ? BuildRegardingAlternateKeyUrl()
                : $"{_regardingEntitySet}({_regardingObjectId})";
            payload["objectid_" + _regardingEntityType + "@odata.bind"] = $"/{target}";
        }

        if (_subjectSet)
            payload["subject"] = _subject;

        if (_noteTextSet)
            payload["notetext"] = _noteText;

        switch (_fileChange)
        {
            case FileChange.Attach:
                payload["filename"] = _fileName;
                payload["mimetype"] = _mimeType;
                payload["isdocument"] = true;
                break;

            case FileChange.Remove:
                // All four: clearing only documentbody leaves the name, and only isdocument leaves the content.
                payload["documentbody"] = null;
                payload["filename"] = null;
                payload["mimetype"] = null;
                payload["isdocument"] = false;
                break;
        }

        return payload;
    }

    // The content is sent base64-encoded in the JSON body. A seekable stream is read straight into an array of its
    // length; another is buffered, and its buffer encoded without copying it again.
    private async Task AddFileContentAsync(JsonObject payload, CancellationToken ct)
    {
        if (_fileChange != FileChange.Attach)
            return;

        if (_fileBytes != null)
        {
            payload["documentbody"] = Convert.ToBase64String(_fileBytes);
            return;
        }

        var stream = _fileStream!;
        if (stream.CanSeek)
        {
            var buffer = new byte[stream.Length - stream.Position];
            await stream.ReadExactlyAsync(buffer, ct).ConfigureAwait(false);
            payload["documentbody"] = Convert.ToBase64String(buffer);
            return;
        }

        using var memory = new MemoryStream();
        await stream.CopyToAsync(memory, ct).ConfigureAwait(false);
        payload["documentbody"] = Convert.ToBase64String(memory.GetBuffer(), 0, (int)memory.Length);
    }

    private string BuildRegardingAlternateKeyUrl()
    {
        if (_regardingAlternateKey == null || _regardingAlternateKey.Count == 0)
            throw new InvalidOperationException("Alternate key must be specified.");

        return $"{_regardingEntitySet}({AlternateKeyFormatter.FormatCompositeKey(_regardingAlternateKey, KeyPlacement.JsonBody)})";
    }

    // The name payloads use for the property, as everywhere else a property is named by a selector.
    private static string GetJsonPropertyName<T, TProperty>(Expression<Func<T, TProperty>> propertyExpression)
        => MemberPathExtractor.GetPropertyName(propertyExpression);

    private static string InferMimeType(string fileName)
    {
        var extension = Path.GetExtension(fileName).ToLowerInvariant();
        return extension switch
        {
            ".pdf" => "application/pdf",
            ".doc" => "application/msword",
            ".docx" => "application/vnd.openxmlformats-officedocument.wordprocessingml.document",
            ".xls" => "application/vnd.ms-excel",
            ".xlsx" => "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet",
            ".ppt" => "application/vnd.ms-powerpoint",
            ".pptx" => "application/vnd.openxmlformats-officedocument.presentationml.presentation",
            ".txt" => "text/plain",
            ".csv" => "text/csv",
            ".html" or ".htm" => "text/html",
            ".xml" => "application/xml",
            ".json" => "application/json",
            ".jpg" or ".jpeg" => "image/jpeg",
            ".png" => "image/png",
            ".gif" => "image/gif",
            ".bmp" => "image/bmp",
            ".svg" => "image/svg+xml",
            ".zip" => "application/zip",
            ".rar" => "application/x-rar-compressed",
            ".7z" => "application/x-7z-compressed",
            ".mp3" => "audio/mpeg",
            ".mp4" => "video/mp4",
            ".avi" => "video/x-msvideo",
            _ => "application/octet-stream"
        };
    }

    // The table's logical name names the regarding navigation property (objectid_{logicalname}).
    private static string InferEntityLogicalName<T>()
        => AttributeNameResolver.ResolveEntityLogicalName(typeof(T)) ?? typeof(T).Name.ToLowerInvariant();

    // Dataverse's default entity set name is the English plural of the logical name.
    private static string Pluralize(string logicalName)
    {
        if (logicalName.Length > 1 && logicalName.EndsWith('y') && !"aeiou".Contains(logicalName[^2]))
            return logicalName[..^1] + "ies";

        if (logicalName.EndsWith('s') || logicalName.EndsWith('x') || logicalName.EndsWith('z')
            || logicalName.EndsWith("ch", StringComparison.Ordinal) || logicalName.EndsWith("sh", StringComparison.Ordinal))
            return logicalName + "es";

        return logicalName + "s";
    }
}
