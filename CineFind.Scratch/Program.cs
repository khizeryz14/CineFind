using Microsoft.Extensions.AI;
using OllamaSharp;

var uri = new Uri("http://localhost:11434");

IEmbeddingGenerator<string, Embedding<float>> embedder = new OllamaApiClient(uri, "nomic-embed-text");

string[] docs = [
    "search_document: Prisoners (2013), a dark crime thriller exploring desperation, morality, justice, and the limits of human conscience.",
    "search_document: Eternal Sunshine of the Spotless Mind (2004), a romantic science-fiction drama about memory, heartbreak, identity, and the enduring nature of love.",
    "search_document: 12 Angry Men (1957), a courtroom drama about twelve jurors, reasonable doubt, prejudice, and the power of rational argument.",
    "search_document: Casablanca (1942), a romantic wartime drama about sacrifice, lost love, moral conviction, and personal responsibility.",
    "search_document: The Apartment (1960), a bittersweet romantic comedy-drama about loneliness, corporate ambition, human decency, and finding genuine connection.",
    "search_document: Witness for the Prosecution (1957), a courtroom mystery about deception, conflicting testimonies, manipulation, and an extraordinary legal twist.",
    "search_document: Chinatown (1974), a neo-noir detective thriller about corruption, moral ambiguity, institutional power, and the impossibility of escaping certain injustices.",
    "search_document: Singin' in the Rain (1952), a musical comedy about Hollywood's transition to sound, featuring extraordinary choreography, charm, and cinematic craftsmanship.",
    "search_document: Lost in Translation (2003), a contemplative romantic drama about alienation, fleeting human connections, loneliness, and the beauty of unspoken communication.",
    "search_document: The Conversation (1974), a psychological conspiracy thriller about surveillance, paranoia, guilt, privacy, and the destructive consequences of obsession."
];

var docEmb = await embedder.GenerateAsync(docs);

string[] queries = [
    "search_query: twelve people in a room arguing about whether a young man is guilty",
    "search_query: sad love story where they erase each other from their minds",
    "search_query: a lonely stranger finds comfort in a foreign city"
];
var qEmb = await embedder.GenerateAsync(queries);

for (int q = 0; q < queries.Length; q++)
{
    Console.WriteLine($"\n{queries[q]}");
    var top = docEmb
        .Select((d, i) => (
            Title: docs[i][17..(docs[i].IndexOf(')') + 1)],   // 17 = length of "search_document: "
            Score: CosineSimilarity(qEmb[q].Vector.Span, d.Vector.Span)))
        .OrderByDescending(x => x.Score)
        .Take(3);
    foreach (var (title, score) in top)
        Console.WriteLine($"  {score:F3}  {title}");
}

static float CosineSimilarity(ReadOnlySpan<float> a, ReadOnlySpan<float> b)
{
    float dotProduct = 0;
    float magnitudeA = 0;
    float magnitudeB = 0;

    for (int i = 0; i < a.Length; i++)
    {
        dotProduct += a[i] * b[i];

        magnitudeA += a[i] * a[i];
        magnitudeB += b[i] * b[i];
    }

    magnitudeA = MathF.Sqrt(magnitudeA);
    magnitudeB = MathF.Sqrt(magnitudeB);

    return dotProduct / (magnitudeA * magnitudeB);
}