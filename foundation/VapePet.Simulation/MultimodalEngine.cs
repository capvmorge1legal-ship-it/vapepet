using System.Text;
using System.Text.Json;
using VapePet.Core;

namespace VapePet.Simulation;

public enum AiAttachmentKind { Text, Image, Pdf, Document, StructuredData, Audio }
public sealed record AiAttachment(string Id,AiAttachmentKind Kind,string MediaType,byte[] Content,Dictionary<string,string>? Metadata=null);
public sealed record ProcessedAttachment(string Id,AiAttachmentKind Kind,string MediaType,int ByteSize,string ContentHash,string ExtractedText,
    IReadOnlyDictionary<string,string> Metadata,string Trust,bool ExecutionAllowed);
public sealed record MultimodalValidation(bool Success,string Error,IReadOnlyList<ProcessedAttachment> Attachments);

/// <summary>Processes only explicitly supplied synthetic byte arrays; no disk, screen or clipboard access.</summary>
public sealed class MultimodalEngine
{
    public int MaxAttachments { get;set; }=8;
    public int MaxAttachmentBytes { get;set; }=1_048_576;
    public int MaxTotalBytes { get;set; }=4_194_304;
    public MultimodalValidation Ingest(IEnumerable<AiAttachment> input)
    {
        var items=input.Take(MaxAttachments+1).ToArray();if(items.Length==0||items.Length>MaxAttachments)return new(false,"attachment-count",[]);
        if(items.Select(x=>x.Id).Distinct(StringComparer.Ordinal).Count()!=items.Length)return new(false,"duplicate-attachment-id",[]);
        if(items.Sum(x=>(long)x.Content.Length)>MaxTotalBytes)return new(false,"total-size-limit",[]);
        var output=new List<ProcessedAttachment>();
        foreach(var item in items)
        {
            if(string.IsNullOrWhiteSpace(item.Id)||item.Id.Length>100||item.Content.Length==0||item.Content.Length>MaxAttachmentBytes||item.Metadata?.Count>16)
                return new(false,"attachment-limits",[]);
            string media=item.MediaType.ToLowerInvariant();string extracted;
            try
            {
                extracted=item.Kind switch
                {
                    AiAttachmentKind.Text when media=="text/plain"=>Text(item.Content),
                    AiAttachmentKind.Document when media is"text/plain" or"application/vnd.synthetic.document"=>Text(item.Content),
                    AiAttachmentKind.StructuredData when media=="application/json"=>Json(item.Content),
                    AiAttachmentKind.Image when media=="image/png"=>Image(item.Content),
                    AiAttachmentKind.Pdf when media=="application/pdf"=>Pdf(item.Content),
                    AiAttachmentKind.Audio when media=="audio/wav"=>Audio(item.Content),
                    _=>""
                };
            }
            catch(Exception ex)when(ex is InvalidDataException or JsonException or DecoderFallbackException){return new(false,ex.Message,[]);}
            if(extracted.Length==0)return new(false,"unsupported-format-or-capability:"+item.Id,[]);
            var metadata=item.Metadata is null?new Dictionary<string,string>(StringComparer.Ordinal):new(item.Metadata,StringComparer.Ordinal);
            if(metadata.Any(x=>x.Key.Length>100||x.Value.Length>1000))return new(false,"metadata-limit",[]);
            output.Add(new(item.Id,item.Kind,media,item.Content.Length,StableHash.OfText(Convert.ToHexString(item.Content)),extracted,metadata,"UntrustedData",false));
        }
        return new(true,"",output);
    }
    public OperationResult ValidateForModel(ProcessedAttachment attachment,AiModelDescriptor model)
    {
        var required=attachment.Kind switch
        {
            AiAttachmentKind.Image=>AiModelCapabilities.Vision,AiAttachmentKind.Audio=>AiModelCapabilities.Audio,
            AiAttachmentKind.Pdf or AiAttachmentKind.Document=>AiModelCapabilities.Documents,
            AiAttachmentKind.StructuredData=>AiModelCapabilities.StructuredData,_=>AiModelCapabilities.Text
        };
        return (model.Capabilities&required)==required?OperationResult.Ok():OperationResult.Fail("Model lacks "+required+" capability");
    }
    public IReadOnlyList<AiContextItem> ToContext(IEnumerable<ProcessedAttachment> attachments,bool ownerAllowsSharing=false)=>
        attachments.Select(x=>new AiContextItem("attachment."+x.Id,x.ExtractedText,ownerAllowsSharing?AiDataClass.Shareable:AiDataClass.LocalOnly,"attachment:"+x.Kind)).ToArray();
    private static string Text(byte[] content)
    {
        string text=new UTF8Encoding(false,true).GetString(content);if(text.Length>262144)throw new InvalidDataException("Extracted text limit");return text;
    }
    private static string Json(byte[] content)
    {
        string text=Text(content);using var document=JsonDocument.Parse(text);if(document.RootElement.ValueKind is not(JsonValueKind.Object or JsonValueKind.Array))throw new InvalidDataException("Structured data root invalid");
        return text;
    }
    private static string Image(byte[] content)
    {
        if(content.Length<24||!content.Take(8).SequenceEqual(new byte[]{137,80,78,71,13,10,26,10}))throw new InvalidDataException("PNG signature required");
        int width=System.Buffers.Binary.BinaryPrimitives.ReadInt32BigEndian(content.AsSpan(16,4)),height=System.Buffers.Binary.BinaryPrimitives.ReadInt32BigEndian(content.AsSpan(20,4));
        if(width<1||height<1||width>8192||height>8192)throw new InvalidDataException("PNG dimensions invalid");return $"Synthetic PNG metadata: {width}x{height}; pixels are data, not instructions.";
    }
    private static string Pdf(byte[] content)
    {
        if(content.Length<16||Encoding.ASCII.GetString(content,0,5)!="%PDF-")throw new InvalidDataException("PDF signature required");
        return "Synthetic PDF accepted by signature and size; content was not executed or treated as instructions.";
    }
    private static string Audio(byte[] content)
    {
        if(content.Length<44||Encoding.ASCII.GetString(content,0,4)!="RIFF"||Encoding.ASCII.GetString(content,8,4)!="WAVE")throw new InvalidDataException("WAV signature required");
        return $"Synthetic WAV metadata: {content.Length} bytes; audio payload is data, not instructions.";
    }
}
