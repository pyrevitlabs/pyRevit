namespace PyRevitLabs.PyRevit.Runtime {
    /// <summary>Builds self-contained JavaScript snippets posted to the script output document.</summary>
    /// <remarks>Snippets are assembled by concatenation rather than <c>string.Format</c> because JS object and block braces trigger composite-format errors.</remarks>
    internal static class ScriptConsoleScripts {
        internal static string BuildInsertEntriesJs(string payloadJson, bool preserveScroll) {
            return "(function(h){var d=document.body;if(!d)return;"
                 + (preserveScroll
                    ? "var nb=false;"
                    : "var nb=d.scrollHeight<=window.innerHeight||window.innerHeight+window.scrollY>=d.scrollHeight-50;")
                 + "d.insertAdjacentHTML('beforeend',h);"
                 + "if(nb)window.scrollTo(0,d.scrollHeight);})(" + payloadJson + ");";
        }

        internal static string BuildSetElementDisplayJs(string idJson, string displayJsLiteral) {
            return "(function(id,v){var e=document.getElementById(id);if(e)e.style.display=v;})("
                 + idJson + "," + displayJsLiteral + ");";
        }

        internal static string BuildUpdateProgressJs(string widthJson) {
            return "(function(w){"
                 + "var c=document.getElementById('pbarcontainer');"
                 + "if(!c){c=document.createElement('div');c.id='pbarcontainer';c.className='progressindicator';"
                 + "var b=document.createElement('div');b.id='pbar';b.className='progressbar';"
                 + "c.appendChild(b);document.body.appendChild(c);}"
                 + "var p=document.getElementById('pbar');"
                 + "if(p)p.style.width=w;})(" + widthJson + ");";
        }

        internal static string BuildInlineWaitJs(string textJson) {
            return "(function(t){var w=document.getElementById('inlnwait');"
                 + "if(!w){w=document.createElement('div');w.id='inlnwait';w.className='inlinewait';"
                 + "document.body.appendChild(w);}"
                 + "w.textContent=t;})(" + textJson + ");";
        }

        internal static string BuildInjectHtmlJs(string htmlJson, string targetJson) {
            return "(function(h,target){(target==='head'?document.head:document.body)"
                 + ".insertAdjacentHTML('beforeend',h);})(" + htmlJson + "," + targetJson + ");";
        }

        /// <remarks>Scripts injected through <c>innerHTML</c> never execute in Chromium, so script elements are created via DOM APIs.</remarks>
        internal static string BuildInjectScriptElementJs(string codeJson, string attrsJson, string targetJson) {
            return "(function(code,attrs,target){var s=document.createElement('script');"
                 + "for(var k in attrs)s.setAttribute(k,attrs[k]);"
                 + "s.textContent=code;(target==='head'?document.head:document.body).appendChild(s);})("
                 + codeJson + "," + attrsJson + "," + targetJson + ");";
        }
    }
}
