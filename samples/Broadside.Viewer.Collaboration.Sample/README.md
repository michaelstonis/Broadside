# Live annotation review over SignalR

Broadside's viewer has no server and opens no connection. It ships a seam instead: `AnnotationSyncSession` publishes each annotation edit as a small `AnnotationChange` (the annotation's name and an XFDF fragment) through an `IAnnotationSync` your app implements, and applies the changes other viewers send. This sample implements that seam over ASP.NET Core SignalR:

- `AnnotationHub.cs`: a hub that relays each change to the other viewers of the same document. It stores nothing and checks no permissions; a real server would do both.
- `SignalRAnnotationSync.cs`: the `IAnnotationSync` a viewer publishes through, which also hands relayed changes to `AnnotationSyncSession.ApplyAsync`.
- `Program.cs`: hosts the hub, opens one document in two viewer sessions (Ada and Grace), adds a comment as Ada, edits it as Grace, removes it as Ada, and checks that each side follows.

```sh
dotnet run --project samples/Broadside.Viewer.Collaboration.Sample              # the two-reviewer run; exits 1 if they disagree
dotnet run --project samples/Broadside.Viewer.Collaboration.Sample -- serve     # only the hub, at http://localhost:5000/annotations
```

In a viewer app, create the sync session over the view's layer once the document is open, on the UI thread:

```csharp
SignalRAnnotationSync transport = await SignalRAnnotationSync.ConnectAsync(hubUri, documentId, cancellationToken);
var sync = new AnnotationSyncSession(view.Annotations!, transport);
transport.ApplyTo(sync);
sync.Conflict += (_, e) => ShowNotice($"{e.Remote.Author} also edited this comment");
```

SignalR is a dependency of this sample only, never of a Broadside package.
