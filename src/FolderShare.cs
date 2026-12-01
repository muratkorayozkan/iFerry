using System.IO;
using System.Net;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;

internal static partial class BrowserTransfer
{
    internal static Task<(WebApplication Server, string Address)> StartFolderShareAsync(IPAddress ip, string folder)
    {
        var root = new DirectoryInfo(folder);
        if (!root.Exists || IsLink(root)) throw new IOException(L.IsEnglish ? "Choose a local folder." : "Yerel bir klasör seçin.");
        var (server, route) = CreateSession(ip);
        server.Use(async (context, next) =>
        {
            context.Response.Headers.CacheControl = "no-store";
            context.Response.Headers["Referrer-Policy"] = "no-referrer";
            context.Response.Headers["X-Content-Type-Options"] = "nosniff";
            await next();
        });
        server.MapGet(route, () => Results.Content(L.IsEnglish ? FolderPageEnglish : FolderPageTurkish, "text/html; charset=utf-8"));
        server.MapGet(route + "/entries", IResult (string? path) =>
        {
            if (ResolveSharePath(root, path) is not DirectoryInfo directory) return Results.NotFound();
            try
            {
                var entries = directory.EnumerateFileSystemInfos().Where(IsVisibleEntry)
                    .Select(entry => new { entry.Name, Directory = entry is DirectoryInfo })
                    .OrderByDescending(entry => entry.Directory).ThenBy(entry => entry.Name, StringComparer.OrdinalIgnoreCase)
                    .ToArray();
                return Results.Json(new { root.Name, Entries = entries });
            }
            catch (IOException) { return Results.NotFound(); }
            catch (UnauthorizedAccessException) { return Results.NotFound(); }
        });
        server.MapMethods(route + "/download", ["GET", "HEAD"], IResult (string? path) =>
        {
            if (ResolveSharePath(root, path) is not FileInfo file) return Results.NotFound();
            try
            {
                var stream = file.Open(FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete);
                return Results.File(stream, "application/octet-stream", file.Name, enableRangeProcessing: true);
            }
            catch (IOException) { return Results.NotFound(); }
            catch (UnauthorizedAccessException) { return Results.NotFound(); }
        });
        return ListenAsync(server, route);
    }

    static bool IsLink(FileSystemInfo entry) => (entry.Attributes & FileAttributes.ReparsePoint) != 0;

    static bool IsVisibleEntry(FileSystemInfo entry) =>
        (entry.Attributes & (FileAttributes.ReparsePoint | FileAttributes.Hidden | FileAttributes.System)) == 0;

    static FileSystemInfo? ResolveSharePath(DirectoryInfo root, string? path)
    {
        try
        {
            if (!root.Exists || IsLink(root)) return null;
            FileSystemInfo entry = root;
            if (string.IsNullOrEmpty(path)) return entry;
            foreach (var segment in path.Split('/'))
            {
                if (entry is not DirectoryInfo || segment.Length == 0 || segment is "." or ".." ||
                    segment.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 || segment.Contains('\\') ||
                    segment.Contains(':') || segment.TrimEnd(' ', '.') != segment) return null;
                var next = Path.Combine(entry.FullName, segment);
                entry = Directory.Exists(next) ? new DirectoryInfo(next) : new FileInfo(next);
                if (!entry.Exists || !IsVisibleEntry(entry)) return null;
            }
            return entry;
        }
        catch (IOException) { return null; }
        catch (UnauthorizedAccessException) { return null; }
    }

    static readonly string FolderPageEnglish = FolderPage("en", "Shared folder", "Back", "Download", "This folder is empty.", "Could not load the folder. Retrying…");
    static readonly string FolderPageTurkish = FolderPage("tr", "Paylaşılan klasör", "Geri", "İndir", "Bu klasör boş.", "Klasör açılamadı. Yeniden deneniyor…");

    static string FolderPage(string language, string title, string back, string download, string empty, string error) => $$"""
        <!doctype html><html lang="{{language}}"><meta charset="utf-8"><meta name="viewport" content="width=device-width, initial-scale=1">
        <title>{{title}}</title><style>
        body{font:17px system-ui;background:#101820;color:#ecf3f4;margin:auto;max-width:44rem;padding:1.2rem}
        li{display:flex;justify-content:space-between;gap:1rem;padding:.8rem;border-bottom:1px solid #324955;overflow-wrap:anywhere}
        ul{list-style:none;padding:0}a,button{color:#91e4ca}button{font:inherit;background:none;border:1px solid #729c9d;border-radius:.4rem;padding:.45rem;cursor:pointer;text-align:left}
        </style><h1 id="heading">{{title}}</h1><button id="up" hidden>{{back}}</button><p id="status" role="status"></p><ul id="entries"></ul>
        <script>
        const base=location.pathname.replace(/\/$/,'');
        const heading=document.querySelector('#heading'),up=document.querySelector('#up'),
            status=document.querySelector('#status'),entries=document.querySelector('#entries');
        let path=[], signature, loading=false;
        const url=(action,parts)=>base+'/'+action+'?'+new URLSearchParams({path:parts.join('/')});
        async function refresh(){
          if(loading)return;
          loading=true;
          const current=path;
          try{
            const response=await fetch(url('entries',current),{cache:'no-store'});
            if(!response.ok)throw Error();
            const data=await response.json();
            if(current!==path)return;
            heading.textContent=[data.name,...current].join(' / ');
            up.hidden=!current.length;
            status.textContent=data.entries.length?'':'{{empty}}';
            const next=JSON.stringify(data.entries);
            if(next===signature)return;
            signature=next;
            const rows=document.createDocumentFragment();
            for(const item of data.entries){
              const row=document.createElement('li'),target=[...current,item.name];
              if(item.directory){
                const folder=document.createElement('button');
                folder.textContent=item.name+'/';
                folder.onclick=()=>navigate(target);
                row.append(folder);
              }else{
                const name=document.createElement('span'),link=document.createElement('a');
                name.textContent=item.name;
                link.textContent='{{download}}';link.href=url('download',target);
                row.append(name,link);
              }
              rows.append(row);
            }
            entries.replaceChildren(rows);
          }catch{
            if(current===path)status.textContent='{{error}}';
          }finally{
            loading=false;
            if(current!==path)refresh();
          }
        }
        function navigate(next){
          path=next;
          up.hidden=!next.length;
          status.textContent='';
          signature=undefined;
          entries.replaceChildren();
          refresh();
        }
        up.onclick=()=>navigate(path.slice(0,-1));
        window.addEventListener('online',refresh);
        setInterval(()=>{if(!document.hidden)refresh();},3000);
        refresh();
        </script></html>
        """;
}
