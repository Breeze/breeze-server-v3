# AI assistants

An AI coding assistant writes Breeze server code from what it remembers, and much of what it
remembers describes Breeze's older .NET servers, for ASP.NET Web API on .NET Framework, where the
packages and base classes had other names (`Breeze.WebApi` rather than `Breeze.Persistence`). It
also predates 8.0, so it doesn't know that errors now reach the client as
[problem details](error-handling.md), or how to choose their status and type. Such code looks
plausible and doesn't build, or builds and leaves out what the current server does for you.

## IdeaBlade docs

[IdeaBlade docs](https://github.com/Breeze/ideablade-docs), from the team behind Breeze, is an
MCP server that gives the assistant the current documentation instead of its memory:

- this guide, every change from 7.x, the release notes, and this repository's C# source and tests
- the [client docs](https://breeze.github.io/breeze-client-v3/), with the complete API reference,
  and the client's code
- [IdeaBlade Validation](https://github.com/Breeze/ideablade-validation), for rules the client
  and the server share
- the [TempHire](https://github.com/Breeze/temphire.server) sample app, whose server shows a
  `PersistenceManager`, save validation and its controllers in a real application

A search returns a few short passages, each with its source and a link, rather than whole pages
or files, so the assistant's context stays free for your own code. In the sources with code, it
can search the code too, and gets a few methods with their file and lines.

You run the server yourself, in one Docker container that holds it, its database and a local
model that makes the embeddings, so your assistant's questions stay on your machine. The
exception is the optional reranking, which sends a question and its candidate passages to Claude
for better results. MCP clients sign in with OAuth, and a Claude Code plugin adds the skill that
tells Claude to look things up before it writes Breeze code.

## Set it up

The client docs [set it up with Claude Code in three steps](https://breeze.github.io/breeze-client-v3/guide/ai-assistants#set-it-up-with-claude-code):
run the server in Docker, add it to Claude Code, and install the skill. The same server covers
the client and this server, so one setup is enough for both.
