using Microsoft.Extensions.AI;
using OllamaSharp;

var uri = new Uri("http://localhost:11434");

IEmbeddingGenerator<string, Embedding<float>> embedder = new OllamaApiClient(uri, "nomic-embed-text");
var emb = await embedder.GenerateAsync(["search_document: Heat (1995), a crime thriller about a thief and a detective"]);
Console.WriteLine($"Embedding dims: {emb[0].Vector.Length}");

IChatClient chat = new OllamaApiClient(uri, "qwen3:8b");
var reply = await chat.GetResponseAsync("In one sentence, what is Heat (1995) about?");
Console.WriteLine(reply.Text);

//test