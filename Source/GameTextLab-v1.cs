using System;
using System.IO;
using System.IO.Compression;
using System.Text;
using System.Text.RegularExpressions;
using System.Linq;
using System.Collections.Generic;
using System.Security.Cryptography;
using System.Windows.Forms;
using System.Drawing;
using System.Threading.Tasks;
using System.Diagnostics;
using System.Web.Script.Serialization;

class Row {
 public string id,src,location,cn;
 public int pos,len;
 public Encoding enc;
}
class Doc {
 public byte[] raw;
 public string name,text;
 public int bom;
 public Encoding enc;
 public bool json,ks,snr;
 public List<Row> rows=new List<Row>();
}
partial class Project {
 [ThreadStatic] public static Func<bool> StopRequested;
 public static void CheckStop(){if(StopRequested!=null&&StopRequested())throw new OperationCanceledException();}
 public List<Doc> docs=new List<Doc>();
 public List<Row> rows=new List<Row>();
 public List<string> notes=new List<string>();
 public string file,key,hash;
 public bool rk;
 public int lines,names,titles;
 public bool TxtOnly{get{return isf||rk||gdt;}}
 static bool RKIndex(byte[] tail,long length,out int n,out int offset){
  n=offset=0;int t=tail.Length-12;
  if(t<0||BitConverter.ToUInt32(tail,t)!=0x314b52)return false;
  n=BitConverter.ToInt32(tail,t+4);offset=BitConverter.ToInt32(tail,t+8);
  return n>0&&n<=4096&&offset>0&&offset+32L*n+12==length;
 }
 public static bool HasRK(string path){
  try{using(var f=File.OpenRead(path)){
   if(f.Length<45||f.Length>256L*1024*1024)return false;
   f.Seek(-12,SeekOrigin.End);var reader=new BinaryReader(f);int count,at;
   if(!RKIndex(reader.ReadBytes(12),f.Length,out count,out at))return false;
   f.Position=at;
   for(int i=0;i<count;i++){
    string entry=Encoding.ASCII.GetString(reader.ReadBytes(16)).TrimEnd('\0');
    if(entry.EndsWith(".BIN",StringComparison.OrdinalIgnoreCase))return true;
    f.Position+=16;
   }
  }}catch(IOException){}catch(UnauthorizedAccessException){}
  return false;
 }
 static byte[] ExpandRK(byte[] a,int start,int size,int length){
  byte[] win=new byte[4096],outbuf=new byte[length];int pos=4078,k=0,end=start+size;
  while(start<end){
   int mask=a[start++];
   Check(start<end,"RK1 压缩标记缺少数据");
   for(int bit=1;bit<=128&&start<end;bit<<=1){
    int from=0,run=1;bool literal=(mask&bit)!=0;
    if(!literal){
     Check(start+2<=end,"RK1 压缩片段被截断");
     int lo=a[start++],hi=a[start++];from=lo|((hi&240)<<4);run=(hi&15)+3;
    }
    Check(k+run<=length,"RK1 解压长度超出索引");
    for(int j=0;j<run;j++){
     byte v=literal?a[start++]:win[(from+j)&4095];
     outbuf[k++]=v;win[pos]=v;pos=(pos+1)&4095;
    }
   }
  }
  Check(k==length,"RK1 解压长度不符");return outbuf;
 }
 void ReadRK(byte[] data){
  int count,index;Check(RKIndex(data,data.Length,out count,out index),"RK1 索引异常");
  var sjis=E(932);long total=0;int last=0;
  for(int i=0;i<count;i++){
   CheckStop();int t=index+i*32;
   string entry=Encoding.ASCII.GetString(data,t,16).TrimEnd('\0');
   int size=BitConverter.ToInt32(data,t+16),length=BitConverter.ToInt32(data,t+20),method=BitConverter.ToInt32(data,t+24),start=BitConverter.ToInt32(data,t+28);
   Check(start>=last&&size>0&&size<=index-start,"RK1 条目越界");last=start+size;
   if(!entry.EndsWith(".BIN",StringComparison.OrdinalIgnoreCase))continue;
   Check(length>0&&length%144==0&&length<=16777216&&(total+=length)<=67108864&&method==1,"暂不支持此 RK1 脚本结构 · "+entry);
   var raw=ExpandRK(data,start,size,length);
   var d=new Doc{name=entry,enc=sjis};
   for(int off=0;off<length;off+=144){
    int op=raw[off];if((op!=100&&op!=105&&op!=106)||raw[off+1]==0)continue;
    int z=Array.IndexOf(raw,(byte)0,off+1,127);
    string loc=entry+" · "+(off/144+1)+" · "+(op==100?"正文":op==105?"标题":"人名");
    if(z<0){notes.Add(loc+" 字段不完整");continue;}
    try{
     string v=sjis.GetString(raw,off+1,z-off-1);
     if(!Regex.IsMatch(v,@"[ぁ-ヿ一-龥々「」。！？…ーｦ-ﾟ]")||v.Any(char.IsControl)){notes.Add(loc+" 非日文或控制符");continue;}
     d.rows.Add(new Row{src=v,pos=off+1,len=z-off-1,location=loc,enc=SharedUtf8});
     if(op==100)lines++;else if(op==105)titles++;else names++;
    }catch(DecoderFallbackException){notes.Add(loc+" 编码不符");}
   }
   docs.Add(d);
  }
  Check(lines>0,"发现 RK1 容器，未验证到此结构的日文正文。");
 }

 public bool xp,binary,isf,gdt,canFill;
 public string Profile,Advice;
 public static bool IsXP(string path){
  try{using(var f=new BinaryReader(File.OpenRead(path)))return f.ReadBytes(11).SequenceEqual(sig);}
  catch(IOException){return false;}catch(UnauthorizedAccessException){return false;}
 }
 void Classify(){
  if(rk){
   var game=Path.Combine(Path.GetDirectoryName(file),"Game.exe");
   try{canFill=hash==RKOriginal&&File.Exists(game)&&new FileInfo(game).Length==372736&&Hash(File.ReadAllBytes(game))=="8B2FEB76211E92C5D8C319BCDDCDE1A7F8147AE88290973E14E7997042C7FDE8";}
   catch(IOException){}catch(UnauthorizedAccessException){}Profile=canFill?"RK1 · 中文回填":"RK1 日文脚本 · 提取与翻译";
   Advice=docs.Count+" 个脚本 · 正文 "+lines+" 条 · 人名 "+names+" 条 · 标题 "+titles+" 条。"+(canFill?"可回填至独立副本，游戏显示需实测。":"此版本仅支持译文 TXT。");
   return;
  }
  if(gdt){
   Profile="ScriptMagic ISF · 解密提取 · "+docs.Count+" 个脚本 · "+docs.Sum(d=>d.rows.Count)+" 条";
   Advice="自动解密 ScriptMagic 剧本包并提取日文台词/选项。支持导出、本地机翻和导入译文 TXT；此格式只读，不回写游戏脚本。";
   return;
  }
  if(isf){
   Profile="ISF · 仅译文 TXT";Advice="未匹配实测的原版脚本和程序组合。不会调整字体或写入游戏。";
   if(hash==OriginalPack){
    string exe=Path.Combine(Path.GetDirectoryName(file),"Koneko_US.exe");
    try{canFill=File.Exists(exe)&&new FileInfo(exe).Length==1633646&&Hash(File.ReadAllBytes(exe))==OriginalGame;}
    catch(IOException){}catch(UnauthorizedAccessException){}
    if(canFill){Profile="Cat Girl Alliance 美版 · 内嵌中文";Advice="脚本与程序版本均匹配。中文回填会生成带中文字体设置的独立副本。";}
    else Advice="已识别美版剧情，但同目录程序缺失或版本不匹配。仅可处理译文。";
   }
  }else if(xp){Profile="XP3 · "+FileCount+" 个文件 · "+ScriptCount+" 个脚本 · "+ScriptLines+" 行";Advice="默认只列出含日文假名的片段。支持 KS / PuppetEngine SNR 文本脚本；查看纯汉字请勾选后重新扫描。完整回写保留当前包全部资源。";}
  else if(binary){Profile="二进制候选 · 等长副本";Advice="未识别可直接回填的脚本。候选可能是程序数据，需人工核对。不会应用专用显示修复。";}
  else{Profile=Path.GetExtension(file).TrimStart('.').ToUpperInvariant()+" · 文本副本";Advice="按原编码生成副本。请核对控制符、路径和变量，尤其是 JSON 中的非对白字符串。";}
 }

 static readonly Encoding SharedUtf8=E(65001);
 static Encoding E(int n){return Encoding.GetEncoding(n,EncoderFallback.ExceptionFallback,DecoderFallback.ExceptionFallback);}
 static Regex kana=new Regex(@"[ぁ-ゖァ-ヺーｦ-ﾝ]",RegexOptions.Compiled);
 static Regex han=new Regex(@"[一-龥]",RegexOptions.Compiled);
 static Regex tokens=new Regex(@"\[[^\]\r\n]*\]|\{[^{}\r\n]*\}|<[^<>\r\n]*>|\\(?:[a-zA-Z]+|.)|%(?:\d+\$)?[-+0-9.]*[a-zA-Z%]|[\t\r\n]",RegexOptions.Compiled);
 public static string Marks(string s){return string.Join("\0",tokens.Matches(s).Cast<Match>().Select(m=>m.Value));}
 static string Hash(byte[] b){using(var h=SHA256.Create())return BitConverter.ToString(h.ComputeHash(b)).Replace("-","");}
 static void Check(bool ok,string why){if(!ok)throw new InvalidDataException(why);}
 public static string Flat(string s){return s.Replace("\\","\\\\").Replace("\t","\\t").Replace("\r","\\r").Replace("\n","\\n");}
 static string Unflat(string s){return Regex.Replace(s,@"\\([\\trn])",m=>m.Groups[1].Value=="t"?"\t":m.Groups[1].Value=="r"?"\r":m.Groups[1].Value=="n"?"\n":"\\");}
 bool all;
 int mode;
 bool Want(string s){return kana.IsMatch(s)||all&&han.IsMatch(s);}
 void Add(Doc d,int pos,int len,string s,string loc,Encoding enc){
  if(!Want(s))return;
  var r=new Row{src=s,pos=pos,len=len,location=d.name+"  "+loc,enc=enc};
  d.rows.Add(r);
 }
 static JavaScriptSerializer Json(){return new JavaScriptSerializer{MaxJsonLength=32000000};}
 void TextDoc(Doc d){
  var b=d.raw;
  int cp=mode;
  if(b.Length>=3&&b[0]==239&&b[1]==187&&b[2]==191){cp=65001;d.bom=3;}
  else if(b.Length>=2&&b[0]==255&&b[1]==254){cp=1200;d.bom=2;}
  else if(b.Length>=2&&b[0]==254&&b[1]==255){cp=1201;d.bom=2;}
  if(cp==0&&b.Length>=6&&b.Length%2==0){
   foreach(int u in new[]{1200,1201})try{
    string trial=E(u).GetString(b,0,Math.Min(b.Length,4096));
    if(!Regex.IsMatch(trial,@"[\x00-\x08\x0b\x0c\x0e-\x1f]")&&Regex.IsMatch(trial,@"[ぁ-ゖァ-ヺ]{3}")&&Regex.Matches(trial,@"[ぁ-ゖァ-ヺ]").Count*8>=trial.Length){cp=u;break;}
   }catch(DecoderFallbackException){}
  }
  if(cp==0){try{E(65001).GetCharCount(b);cp=65001;}catch(DecoderFallbackException){cp=932;}}
  d.enc=E(cp);
  d.text=d.enc.GetString(b,d.bom,b.Length-d.bom);
  Check(!d.text.Contains("\0")&&d.enc.GetBytes(d.text).SequenceEqual(b.Skip(d.bom)),d.name+" 编码无法无损往返，请手选编码。");
  string s=d.text;
  d.snr=d.name.EndsWith(".snr",StringComparison.OrdinalIgnoreCase);
  if(!xp&&!d.ks&&!d.snr&&!Regex.IsMatch(d.name,@"\.(txt|json|ks|tsv)$",RegexOptions.IgnoreCase))Check(Natural(s)&&s.Count(c=>c==10||c==13||c==9)<100000,"非普通明文");
  d.json=d.name.EndsWith(".json",StringComparison.OrdinalIgnoreCase);
  d.ks=d.name.EndsWith(".ks",StringComparison.OrdinalIgnoreCase);
  if(xp&&(d.ks||d.snr)){ScriptCount++;ScriptLines+=Regex.Matches(s,@"\r\n|[\r\n]").Count+(s.Length>0&&!s.EndsWith("\n")&&!s.EndsWith("\r")?1:0);}
  if(d.snr){
   SnrDoc(d,s);
  }else if(d.json){
   var js=Json();js.DeserializeObject(s);
   foreach(Match m in Regex.Matches(s,@"""(?:\\.|[^""\\])*""")){
    int j=m.Index+m.Length;while(j<s.Length&&char.IsWhiteSpace(s[j]))j++;
    if(j<s.Length&&s[j]==':')continue;
    var v=js.Deserialize<string>(m.Value);
    if(v!=null&&!v.Contains("\0"))Add(d,m.Index,m.Length,v,"字符 "+m.Index,d.enc);
   }
  }else{
   int line=0;bool code=false;
   foreach(Match m in Regex.Matches(s,@"[^\r\n]+|\r\n|[\r\n]")){
    if(m.Value[0]=='\r'||m.Value[0]=='\n'){line++;continue;}
    var t=m.Value.TrimStart();
    if(d.ks){
     if(Regex.IsMatch(t,@"^(?:@|\[)iscript\b",RegexOptions.IgnoreCase))code=true;
     if(code){if(Regex.IsMatch(t,@"^(?:@|\[)endscript\b",RegexOptions.IgnoreCase))code=false;continue;}
     if(Regex.IsMatch(t,@"^[;*@]"))continue;
    }
    foreach(Match part in Regex.Matches(m.Value,d.ks?@"\[[^\]]*\]|[^\[\]\t]+":@"[^\t]+")){
     if(d.ks&&part.Value.StartsWith("["))continue;
     var v=part.Value.Trim();if(v.Length==0)continue;
     Add(d,m.Index+part.Index+part.Value.IndexOf(v,StringComparison.Ordinal),v.Length,v,"行 "+(line+1),d.enc);
    }
   }
  }
  if(d.rows.Count>0||embedded)docs.Add(d);
 }
 void SnrDoc(Doc d,string s){
  // PuppetEngine SNR: dialogue lines begin with 【speaker】 and optionally a voice id,
  // narration is indented with U+3000, and choice captions are the third argument of
  // 選択肢登録. Only replace those visible spans; commands and labels stay byte-exact.
  int line=0;
  foreach(Match m in Regex.Matches(s,@"[^\r\n]+|\r\n|[\r\n]")){
   if(m.Value[0]=='\r'||m.Value[0]=='\n'){line++;continue;}
   string raw=m.Value,trimmed=raw.TrimStart();
   if(trimmed.StartsWith("//"))continue;
   bool choice=false;
   foreach(Match cm in Regex.Matches(raw,@"選択肢登録\s*\([^,\r\n]*,\s*[^,\r\n]*,\s*""((?:\\.|[^""\\\r\n])*)""")){
    Group g=cm.Groups[1];if(g.Length==0)continue;
    Add(d,m.Index+g.Index,g.Length,g.Value,"行 "+(line+1)+" 选项",d.enc);choice=true;
   }
   if(choice)continue;
   int end=m.Index+raw.Length;
   if(raw.StartsWith("\u3000")){
    int start=m.Index;while(start<end&&char.IsWhiteSpace(s[start]))start++;
    if(end>start)Add(d,start,end-start,s.Substring(start,end-start),"行 "+(line+1),d.enc);
    continue;
   }
   if(trimmed.StartsWith("【")){
    Match pre=Regex.Match(trimmed,@"^【[^】\r\n]*】\s*(?:\([^)\r\n]*\))?");
    if(!pre.Success)continue;
    int start=m.Index+(raw.Length-trimmed.Length)+pre.Length;
    while(start<end&&char.IsWhiteSpace(s[start]))start++;
    if(end>start)Add(d,start,end-start,s.Substring(start,end-start),"行 "+(line+1)+"  "+pre.Value.Trim(),d.enc);
   }
  }
 }

 public static bool IsScriptPack(string path){
  if(!File.Exists(path))return false;
  try{using(var r=new BinaryReader(File.OpenRead(path))){
    return Encoding.ASCII.GetString(r.ReadBytes(8))=="SM2MPX10"&&r.ReadBytes(8).Length==8&&Encoding.ASCII.GetString(r.ReadBytes(4))=="ISF\0";
  }}catch(IOException){return false;}catch(UnauthorizedAccessException){return false;}
 }
 void ScriptPack(Doc d){
  var b=d.raw;
  Check(b.Length>=32,"脚本包头部不完整");
  int count=BitConverter.ToInt32(b,8),table=BitConverter.ToInt32(b,28);
  Check(count>0&&count<=50000&&table>=32&&table<=b.Length-count*20,"脚本目录无效");
  int last=table+20*count;
  for(int i=0;i<count;i++){
   int t=table+i*20;
   string name=Encoding.ASCII.GetString(b,t,12).TrimEnd('\0');
   int start=BitConverter.ToInt32(b,t+12),len=BitConverter.ToInt32(b,t+16);
   Check(start>=last&&len>=0&&start<=b.Length-len,"脚本边界无效 "+name);last=start+len;
   if(!name.EndsWith(".ISF",StringComparison.OrdinalIgnoreCase))continue;
   for(int k=start+3;k+3<last;k++){
    if(b[k]!=0xfd||b[k-1]!=255||(b[k-2]!=0&&b[k-2]!=2)||b[k-3]!=0)continue;
    var v=new StringBuilder();int j=k;
    while(j+1<last&&b[j]==0xfd){
     int x=b[j+1];int c=(x>>2)|((x&3)<<6);
     if(c<32||c>126)break;
     v.Append((char)c);j+=2;
    }
    if(j+1>=last||b[j]!=0||b[j+1]!=0||v.Length==0)continue;
    d.rows.Add(new Row{src=v.ToString(),pos=k,len=j-k,location=name+"  0x"+k.ToString("X"),enc=SharedUtf8});
    k=j+1;
   }
  }
  docs.Add(d);
 }
 public static bool IsGdtPack(string path){
  if(!File.Exists(path))return false;
  try{
   using(var f=File.OpenRead(path)){
    if(f.Length<64||f.Length>256L*1024*1024)return false;
    using(var r=new BinaryReader(f)){
     if(r.ReadByte()!=0x20||r.ReadByte()!=0x01)return false;
     var offsets=new List<long>();
     for(int i=0;i<512;i++){
      if(f.Position+16>f.Length)break;
      byte[] nb=r.ReadBytes(12);int z=Array.IndexOf(nb,(byte)0);
      if(z<0)z=12;if(z<=0)break;
      string nm=Encoding.ASCII.GetString(nb,0,z);
      if(!Regex.IsMatch(nm,@"^[A-Za-z0-9_\-]{1,11}\.ISF$",RegexOptions.IgnoreCase))break;
      uint off=r.ReadUInt32();
      if(off<2+16L*(i+1)||off>=f.Length)break;
      offsets.Add(off);
     }
     if(offsets.Count<1)return false;
     long first=offsets[0],end=f.Length;
     foreach(long off in offsets)if(off>first&&off<end)end=off;
     if(end-first<12)return false;
     f.Position=first;
     byte[] hdr=r.ReadBytes(8);
     if(hdr.Length!=8||BitConverter.ToUInt16(hdr,4)!=0x9795)return false;
     int head=BitConverter.ToInt32(hdr,0);
     return head>=8&&head<=end-first;
    }
   }
  }catch(IOException){return false;}catch(UnauthorizedAccessException){return false;}
 }
 static List<KeyValuePair<string,int>> GdtEntries(byte[] b){
  var list=new List<KeyValuePair<string,int>>();
  if(b.Length<64||b[0]!=0x20||b[1]!=0x01)return list;
  for(int i=0;i<512;i++){
   int p=2+i*16;if(p+16>b.Length)break;
   int z=Array.IndexOf(b,(byte)0,p,12);if(z<0)z=p+12;if(z<=p)break;
   string nm=Encoding.ASCII.GetString(b,p,z-p);
   if(!Regex.IsMatch(nm,@"^[A-Za-z0-9_\-]{1,11}\.ISF$",RegexOptions.IgnoreCase))break;
   int off=BitConverter.ToInt32(b,p+12);
   if(off<2+16*(i+1)||off>=b.Length)break;
   list.Add(new KeyValuePair<string,int>(nm,off));
  }
  return list;
 }
 static string GdtText(byte[] b,int start,int end){
  // ScriptMagic ISF: hiragana and part of katakana use a one-byte table,
  // while kanji, voiced/small katakana and the remaining katakana use CP932.
  const string hira="あいうえおかがきぎくぐけげこごさざしじすずせぜそぞただちぢっつづてでとどなにぬねのはばひびふぶへべほぼまみむめもゃやゅゆょよらりるれろわをん";
  const string kata="アイウエオカキクケコサシスセソタチッツテトナニ";
  const string kata2="ネノハヒフヘホマミムメモヤ";
  var sb=new StringBuilder();bool lineStart=true;
  for(int i=start;i<end;){
   int x=b[i];
   if(x==0){
    if(i+1<end&&b[i+1]==6){sb.Append('\n');i+=2;lineStart=true;continue;}
    break;
   }
   if(x<0x80){
    char ch='\0';
    if(x>=0x15&&x<=0x5A){
     if(x==0x20){i++;continue;}
     ch=hira[x-0x15];
    }else if(x>=0x5B&&x<=0x71)ch=kata[x-0x5B];
    else if(x==0x72)ch='け';
    else if(x>=0x73&&x<=0x7F)ch=kata2[x-0x73];
    else if(x==2){if(!lineStart)ch='、';}
    else if(x==3)ch='。';
    else{i++;continue;}
    if(ch!='\0'){sb.Append(ch);lineStart=false;}
    i++;continue;
   }
   // 0xFF is the page/redraw marker inside a text stream, not CP932 data.
   if(x==0xFF){i++;continue;}
   if(i+1<end){
    try{
     string s=E(932).GetString(b,i,2);
     if(s.Length==1){sb.Append(s);i+=2;lineStart=false;continue;}
    }catch(DecoderFallbackException){}
   }
   i++;
  }
  return sb.ToString();
 }
 void GdtPack(Doc d){
  var b=d.raw;
  var entries=GdtEntries(b);
  Check(entries.Count>0,"ScriptMagic ISF 索引无效");
  int table=2+16*entries.Count;
  var parts=entries.OrderBy(e=>e.Value).ToList();
  Check(parts[0].Value>=table,"ScriptMagic ISF 首个脚本偏移无效");
  int found=0;
  for(int i=0;i<parts.Count;i++){
   CheckStop();
   string name=parts[i].Key;int start=parts[i].Value,end=i+1<parts.Count?parts[i+1].Value:b.Length;
   Check(start>=table&&end>start,"ScriptMagic ISF 脚本边界无效 "+name);
   int length=end-start;var plain=new byte[length];
   Array.Copy(b,start,plain,0,length);
   for(int j=8;j<length;j++)plain[j]=(byte)((plain[j]>>2)|((plain[j]&3)<<6));
   Check(length>=8&&BitConverter.ToUInt16(plain,4)==0x9795,"ScriptMagic ISF 版本不符 "+name);
   int head=BitConverter.ToInt32(plain,0);
   Check(head>=8&&head<=length,"ScriptMagic ISF 指令流起点无效 "+name);
   var doc=new Doc{name=name,raw=plain,enc=SharedUtf8};
   int p=head;
   while(p<length){
    Check(p+2<=length,"ScriptMagic ISF 指令被截断 "+name);
    int op=plain[p],flag=plain[p+1],ln=flag,hdr=2;
    Check(flag<0x82,"ScriptMagic ISF 指令长度标记无效 "+name);
    if(flag==0x80){Check(p+3<=length,"ScriptMagic ISF 指令被截断 "+name);ln=plain[p+2];hdr=3;}
    else if(flag==0x81){Check(p+3<=length,"ScriptMagic ISF 指令被截断 "+name);ln=plain[p+2]+0x100;hdr=3;}
    Check(ln>=hdr&&p+ln<=length,"ScriptMagic ISF 指令长度无效 "+name+" @0x"+p.ToString("X")+" flag=0x"+flag.ToString("X")+" len="+ln+" seg="+length);
    if(op==0x2B){
     int payload=p+hdr,stop=p+ln,ff=-1;
     for(int k=payload;k<stop;k++)if(plain[k]==0xff){ff=k;break;}
     if(ff>=0&&ff+1<stop){
      string src=GdtText(plain,ff+1,stop);
      if(src.Trim().Length>0){
       doc.rows.Add(new Row{src=src,pos=start+ff+1,len=stop-ff-1,location=name+"  0x"+((start+ff+1).ToString("X")),enc=SharedUtf8});
       found++;
      }
     }
    }
    p+=ln;
   }
   docs.Add(doc);
  }
  Check(found>0,"发现 ScriptMagic ISF 容器，但未提取到可读文本。");
 }
 static bool LooksJapanese(string s,bool includeHan){
  if(Regex.IsMatch(s,@"(.)\1{3,}|[ｦ-ﾟ].*[A-Za-z$%]|[A-Za-z$%].*[ｦ-ﾟ]"))return false;
  if(Regex.IsMatch(s,@"^[ｦ-ﾟ]{4,}[！。？]*$"))return true;
  int n=Regex.Matches(s,@"[ぁ-ゖァ-ヺ]").Count;
  if(n==0)return includeHan&&Regex.IsMatch(s,@"^[一-龥]{3,}[。！？]?$");
  return n>=2&&Regex.IsMatch(s,@"[ぁ-ゖァ-ヺー一-龥]{2}")&&Regex.Matches(s,@"[ぁ-ゖァ-ヺー一-龥]").Count*3>=s.Length;
 }
  public const string SecMessage="SAS5 / SEC5 文本容器 · 请用随附的 SAS5 文本工具提取和回写。";
 public static bool Sec(string path){
  using(var f=File.OpenRead(path))return f.ReadByte()==83&&f.ReadByte()==69&&f.ReadByte()==67&&f.ReadByte()==53;
 }
 public bool plain;
 static bool Natural(string t){
  return Regex.IsMatch(t,@"[ぁ-ゖァ-ヺ]{2}")&&!Regex.IsMatch(t,@"[\x00-\x08\x0b\x0c\x0e-\x1f\x7f\ufffd]");
 }
 static bool Dialogue(string t){
  return t.Length<=2048&&!Regex.IsMatch(t,@"^[;#@*]|[{}\[\]<>=\\%$""|]|//");
 }
 bool Plain(Doc d){
  if(d.raw.Length>16777216||d.raw.Length<4)return false;
  var trial=new Doc{name=d.name,raw=d.raw};
  try{TextDoc(trial);}
  catch(ArgumentException){return false;}catch(InvalidDataException){return false;}catch(InvalidOperationException){return false;}
  docs.Remove(trial);
  if(!Natural(trial.text))return false;
  trial.rows.RemoveAll(r=>!Dialogue(r.src));
  docs.Add(trial);plain=true;return true;
 }
 public static bool Sample(string path,ref int budget){
  if(budget<=0)return false;
  using(var f=File.OpenRead(path)){
   if(f.Length<4||f.Length>256L*1024*1024)return false;
   var b=new byte[(int)Math.Min(Math.Min(16384,budget),f.Length)];
   int n=f.Read(b,0,b.Length);budget-=b.Length;
   foreach(int cp in new[]{65001,932,1200,1201}){
    var e=E(cp);
    try{
     var c=new char[e.GetMaxCharCount(n)];
     int k=e.GetDecoder().GetChars(b,0,n,c,0,false);
     string t=new string(c,0,k);
     if(Natural(t)||t.Split('\0').Any(x=>x.Length>=4&&x.Length<=512&&Natural(x)&&LooksJapanese(x,false)))return true;
    }catch(DecoderFallbackException){}
   }
   return false;
  }
 }
 void Binary(Doc d){
  var b=d.raw;
  var list=new List<Row>();
  foreach(int cp in mode==0?new[]{65001,1200,932}:new[]{mode}){
   var e=E(cp);int step=cp==1200||cp==1201?2:1;
   for(int shift=0;shift<step;shift++){
    int start=shift;
    for(int i=shift;i+step<=b.Length;i+=step){
     if((i&65534)==0)CheckStop();if(b[i]!=0||step==2&&b[i+1]!=0)continue;
     int n=i-start;
     if(n>=4&&n<=8192){
      if(step==1){bool high=false,ok=true;for(int j=start;j<i;j++){if(b[j]<32){ok=false;break;}if(b[j]>127)high=true;}if(!ok||!high){start=i+step;continue;}}
      
      try{
       string s=e.GetString(b,start,n);
       if(Want(s)&&!Regex.IsMatch(s,@"[^ -~\u3000-\u30ff\u4e00-\u9fff\uff01-\uffef…—★☆♪♡]")&&
        LooksJapanese(s,all)&&e.GetBytes(s).SequenceEqual(new ArraySegment<byte>(b,start,n)))
        Add(d,start,n,s,"0x"+start.ToString("X")+" · "+n+" B",e);
      }catch(DecoderFallbackException){}
     }
     start=i+step;
    }
   }
  }
  int end=0;
  foreach(var r in d.rows.OrderBy(r=>r.pos).ThenByDescending(r=>r.len)){
   if(r.pos<end)continue;list.Add(r);end=r.pos+r.len;
  }
  d.rows=list;docs.Add(d);
 }
 public bool embedded;
 public string NextPatch;
 Dictionary<string,string> sources=new Dictionary<string,string>(StringComparer.OrdinalIgnoreCase);
 static string Fingerprint(string path){
  using(var f=File.OpenRead(path))using(var sha=SHA256.Create())return BitConverter.ToString(sha.ComputeHash(f)).Replace("-","");
 }
 public static long EmbeddedOffset(string path){
  using(var f=new BinaryReader(File.OpenRead(path))){
   var stream=f.BaseStream;if(stream.Length<19||f.ReadUInt16()!=0x5a4d)return -1;
   byte[] window=new byte[262144+10];
   for(long at=0;at<=stream.Length-19;at+=262144){
    CheckStop();stream.Position=at;int n=stream.Read(window,0,window.Length);
    for(int j=0;j+11<=n;j++){
     j=Array.IndexOf(window,(byte)88,j,n-j);if(j<0||j+11>n)break;
     int i=1;while(i<11&&window[j+i]==sig[i])i++;
     if(i!=11||at+j>stream.Length-19)continue;
     stream.Position=at+j+11;long index=f.ReadInt64();
     if(index<19||index>stream.Length-at-j-9)continue;
     stream.Position=at+j+index;int flags=f.ReadByte();
     if(flags!=0&&flags!=1)continue;
     long size=f.ReadInt64();
     if(size>0&&size<=stream.Length-stream.Position)return at+j;
    }
   }
   return -1;
  }
 }
 static string BaseKS(string name){return Path.GetFileName(name.Replace('/','\\'));}
 class Archive {
  public long origin;
  public byte[] index;
  public Dictionary<string,Record> entries;
 }
 Dictionary<string,Archive> archives=new Dictionary<string,Archive>();
 Dictionary<Doc,string> owners=new Dictionary<Doc,string>(), internalNames=new Dictionary<Doc,string>();
 void ReadGame(long offset){
  embedded=xp=true;
  var effective=new Dictionary<string,Doc>(StringComparer.OrdinalIgnoreCase);
  var label=new Dictionary<string,string>(StringComparer.OrdinalIgnoreCase);
  var directory=Path.GetDirectoryName(file);
  int sequence=1;
  for(;;sequence++){
   string path=sequence==1?file:Path.Combine(directory,sequence==2?"patch.xp3":"patch"+(sequence-1)+".xp3");
   if(!File.Exists(path)){NextPatch=Path.GetFileName(path);break;}
   CheckStop();var digest=Fingerprint(path);
   docs.Clear();records.Clear();ReadXP(path,sequence==1?offset:0);
   sources.Add(path,digest);
   archives[path]=new Archive{origin=sequence==1?offset:0,index=xpIndex,entries=new Dictionary<string,Record>(records,StringComparer.OrdinalIgnoreCase)};
   foreach(var d in docs){owners[d]=path;internalNames[d]=d.name;}
   var layer=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
   foreach(var name in records.Keys.Where(n=>n.EndsWith(".ks",StringComparison.OrdinalIgnoreCase))){
    string key=BaseKS(name);
    Check(layer.Add(key),"发现不同目录下同名脚本，无法自动选择："+key);
    effective.Remove(key);
   }
   foreach(var doc in docs.Where(d=>d.ks)){
    var key=BaseKS(doc.name);effective[key]=doc;label[key]=Path.GetFileName(path);
   }
  }
  docs.Clear();records.Clear();xpIndex=null;
  foreach(var pair in effective.OrderBy(x=>Regex.IsMatch(x.Key,@"^cp[0-9]",RegexOptions.IgnoreCase)?0:1).ThenBy(x=>x.Key,StringComparer.OrdinalIgnoreCase)){
   var doc=pair.Value;doc.name=pair.Key;
   foreach(var r in doc.rows)r.location=label[pair.Key]+" / "+pair.Key+" "+r.location.Substring(doc.name.Length>r.location.Length?0:Math.Max(0,r.location.LastIndexOf("行 ",StringComparison.Ordinal)));
   docs.Add(doc);
  }
  hash=Hash(Encoding.UTF8.GetBytes(string.Join("|",sources.OrderBy(x=>x.Key,StringComparer.OrdinalIgnoreCase).Select(x=>x.Value))));
  Profile="内嵌 XP3 · "+sources.Count+" 个来源 · "+docs.Count+" 个有效 KS";
  Advice="按脚本文件名合并连续补丁，默认仅显示含假名的片段。按来源另存完整 EXE 和 XP3 副本。";
 }

 public Project(string path,int cp,bool include):this(path,cp,include,-1){}
 public bool parallelText;
 public bool Native;
 string[] originalLines;
 const string Placeholder="【空白占位】";
 public static string LineSource(string path){
  bool dir=Directory.Exists(path);
  if(!dir&&!Regex.IsMatch(Path.GetFileName(path),@"^(project\.json|(ja|zh)\.lines\.txt)$",RegexOptions.IgnoreCase))return null;
  var root=dir?path:Path.GetDirectoryName(Path.GetFullPath(path));
  var ja=Path.Combine(root,"ja.lines.txt");
  return File.Exists(ja)?ja:null;
 }
 static string[] ReadLinesStrict(string path){
  Check(new FileInfo(path).Length<=16777216,"逐行文本超过 16 MiB。");
  return File.ReadAllLines(path,new UTF8Encoding(false,true));
 }
 void ValidateLines(string[] values){
  Check(values.Length==originalLines.Length,"行数不符，需 "+originalLines.Length+" 行，实际 "+values.Length+" 行。");
  for(int i=0;i<values.Length;i++){
   var t=values[i];var src=originalLines[i];
   bool locked=src==Placeholder||string.IsNullOrWhiteSpace(src);
   Check(locked?t==src:!string.IsNullOrWhiteSpace(t)&&t!=Placeholder&&t.IndexOfAny(new[]{'\r','\n','\0'})<0,"第 "+(i+1)+" 行为空、含换行或占位不符。");
  }
 }
 void LoadLines(string[] values){
  ValidateLines(values);
  foreach(var r in rows)r.cn=values[r.pos]==r.src?null:values[r.pos];
  Matched=rows.Count;ImportInfo="逐行核对通过，已有译文 "+rows.Count(r=>r.cn!=null)+" 条。";
 }
 void ReadPair(string ja){
  parallelText=true;file=ja;hash=Fingerprint(file);key=hash.Substring(0,12)+"-0K";
  originalLines=ReadLinesStrict(ja);ValidateLines(originalLines);
  var doc=new Doc{name="ja.lines.txt"};docs.Add(doc);
  for(int i=0;i<originalLines.Length;i++){
   string t=originalLines[i];if(t==Placeholder||string.IsNullOrWhiteSpace(t))continue;
   var r=new Row{src=t,enc=E(65001),pos=i,len=t.Length,id=key+"-"+(i+1).ToString("D6"),location="原文第 "+(i+1)+" 行"};
   rows.Add(r);doc.rows.Add(r);
  }
  var zh=Path.Combine(Path.GetDirectoryName(ja),"zh.lines.txt");
  if(File.Exists(zh))LoadLines(ReadLinesStrict(zh));
  Profile="SAS5 逐行明文 · "+originalLines.Length+" 行";
  Advice="保留空行和占位，已有译文 "+rows.Count(r=>r.cn!=null)+" 条。第 4 步另存无编号 UTF-8 译稿。";
 }
 public void SaveLines(string path){
  Check(Fingerprint(file)==hash,"原文已变化，请重开项目。");
  var values=(string[])originalLines.Clone();
  foreach(var r in rows)values[r.pos]=r.cn??r.src;
  ValidateLines(values);
  using(var w=new StreamWriter(new FileStream(path,FileMode.CreateNew),new UTF8Encoding(false,true)))
   foreach(var t in values)w.WriteLine(t);
 }
 public Project(string path,int cp,bool include,long offset){
  var ja=LineSource(path);if(ja!=null){ReadPair(ja);return;}
  file=Path.GetFullPath(path);mode=cp;all=include;
  string ext=Path.GetExtension(file).ToLowerInvariant();
  xp=ext==".xp3"||IsXP(file);
  if(offset>=0)ReadGame(offset);
  else if(xp)ReadXP(file,0);
  else{
   Check(new FileInfo(file).Length<=256L*1024*1024,"单文件扫描上限 256 MiB。大资源请先按格式拆分。");
   var d=new Doc{name=Path.GetFileName(file),raw=File.ReadAllBytes(file)};
   if(Sec(file))throw new InvalidDataException(SecMessage);
   if(HasRK(file)){rk=true;ReadRK(d.raw);}
   else if(IsGdtPack(file)){gdt=true;GdtPack(d);}
   else if(IsScriptPack(file)){isf=true;ScriptPack(d);}
   else if(ext==".ks"||ext==".snr"||ext==".txt"||ext==".json"||ext==".tsv")TextDoc(d);
   else if(ext==".exe"||ext==".dll"||!Plain(d)){binary=true;Binary(d);}
  }
  if(!embedded){hash=Fingerprint(file);Classify();}
  if(plain){Profile="按内容识别 · 明文副本";Advice="按原编码和换行写回，请核对每行是否为对白。未知脚本语法无法自动校验。";}
  key=hash.Substring(0,12)+(embedded?"-EX"+cp+(all?"H":"K"):rk?"-RK1":gdt?"-GDT1":isf?"-ISF1":(binary?"-B2-":plain?"-PL1-":"-")+cp+(all?"H":"K"));
  int original=0;
  foreach(var d in docs)foreach(var r in d.rows){int number=++original;r.id=key+"-"+number.ToString("D6");rows.Add(r);}
 }
 public void Export(string path){
  using(var w=new StreamWriter(new FileStream(path,FileMode.CreateNew),new UTF8Encoding(true)))
   foreach(var r in rows)w.WriteLine(r.id+"\t"+Flat(r.src));
 }
 [System.Runtime.InteropServices.DllImport("kernel32.dll",CharSet=System.Runtime.InteropServices.CharSet.Unicode,ExactSpelling=true)]
 static extern int LCMapStringW(uint locale,uint flags,string input,int length,StringBuilder output,int capacity);
 static bool Fits(Encoding enc,string text){
  try{return enc.GetString(enc.GetBytes(text))==text;}catch(EncoderFallbackException){return false;}catch(DecoderFallbackException){return false;}
 }
 static readonly string[] pairs="说説 读読 这這 们們 为為 对対 体體 实実 变変 关関 发発 视視 觉覚 听聴 图図 转転 开開 进進 认認 应応 处処 乐楽 气気 卖売 买買 线線 见見 过過 现現 话話 选選 单単 样様 战戦 圆円 边辺 击撃 龙竜 县県 阳陽 广広 译訳 风風 动動 经経 轻軽 车車 个個 让譲 录録 归帰 给給 续続 达達 带帯 结結 断断 绿緑 连連 黑黒 强強 错錯 ・· ·・ 〜～".Split(' ');
 static readonly Lazy<Dictionary<string,string[]>> JisMap=new Lazy<Dictionary<string,string[]>>(()=>{
  var dict=new Dictionary<string,string[]>(StringComparer.Ordinal);
  using(var stream=typeof(Project).Assembly.GetManifestResourceStream("jis.tsv")){
   Check(stream!=null,"未嵌入换字字库，请使用完整版本。");
   using(var reader=new StreamReader(stream,Encoding.UTF8)){
    string line;
    while((line=reader.ReadLine())!=null){var fields=line.Split('\t');dict[fields[0]]=fields;}
   }
  }
  return dict;
 });
 static string JisFallback(string x,Encoding enc){
  string[] entry;
  if(JisMap.Value.TryGetValue(x,out entry)){
   if(entry[1].Length!=0&&Fits(enc,entry[1]))return entry[1];
   if(entry[2].Length!=0)return entry[2];
  }
  string norm=x.Normalize(NormalizationForm.FormKC);
  if(norm!=x&&Fits(enc,norm))return norm;
  return "U+"+char.ConvertToUtf32(x,0).ToString("X4");
 }
 static string Variant(string x,Encoding enc){
  if(Fits(enc,x))return x;
  if(x.Length!=1)return null;
  foreach(string pair in pairs)if(pair[0]==x[0]&&Fits(enc,pair.Substring(1)))return pair.Substring(1);
  if(x[0]<'一'||x[0]>'鿿')return null;
  foreach(uint flag in new uint[]{0x4000000,0x2000000}){
   var b=new StringBuilder(8);
   if(LCMapStringW(0x804,flag,x,1,b,8)==1&&Fits(enc,b.ToString()))return b.ToString();
  }
  return null;
 }
 public List<string> Replacements=new List<string>();
 public int Unresolved;
 public static string ConvertTxt(string path,string dest,int source,int target,bool native){
  Check(target==932||target==936,"请选择目标字符集。");
  Check(new FileInfo(path).Length<=64L*1024*1024,"单次 TXT 换字支持 64 MiB 以内的文件。");
  var bytes=File.ReadAllBytes(path);int skip=0;
  if(bytes.Length>=3&&bytes[0]==239&&bytes[1]==187&&bytes[2]==191){source=65001;skip=3;}
  else if(bytes.Length>=2&&bytes[0]==255&&bytes[1]==254){source=1200;skip=2;}
  else if(bytes.Length>=2&&bytes[0]==254&&bytes[1]==255){source=1201;skip=2;}
  string input;
  try{input=E(source).GetString(bytes,skip,bytes.Length-skip);}
  catch(DecoderFallbackException){throw new InvalidDataException("无法按所选编码读取，请检查原 TXT 编码。");}
  Check(!input.Contains("\0"),"检测到空字节，请核对原 TXT 编码。");
  var enc=E(target);var cache=new Dictionary<string,string>();var log=new List<string>();
  var output=new StringBuilder(input.Length);int bad=0,changed=0,line=0;
  for(int pos=0;pos<input.Length;){
   int end=pos;
   while(end<input.Length&&input[end]!='\r'&&input[end]!='\n')end++;
   string before=input.Substring(pos,end-pos);line++;
   var r=new Row{id="第 "+line+" 行",enc=enc};
   string after=Adapt(r,before,cache,log,ref bad,enc);
   if(target==932&&bad>0)throw new InvalidDataException("第 "+line+" 行包含不能编码的控制符或变量，未写出文件。请核对 "+log.Last());
   if(before!=after)changed++;
   output.Append(after);
   if(end<input.Length&&input[end]=='\r')output.Append(input[end++]);
   if(end<input.Length&&input[end]=='\n')output.Append(input[end++]);
   pos=end;
  }
  var final=output.ToString();bool fallback=native&&(bad>0||!Fits(enc,final));
  if(target==932)Check(Fits(enc,final),"Shift-JIS 往返校验失败，未生成文件。");
  Encoding writer=target==932||native&&!fallback?enc:new UTF8Encoding(true,true);
  var summary="共 "+line+" 行，替换 "+changed+" 行，待处理 "+bad+" 行。输出 "+writer.WebName+
   (fallback?"（有无法表示的字符，已改用 UTF-8 保留原字）":"");
  var report=dest+".review.tsv";
  Check(!File.Exists(dest)&&!File.Exists(report),"目标文件或清单已存在，请换一个文件名。");
  using(var f=new FileStream(dest,FileMode.CreateNew,FileAccess.ReadWrite)){
   using(var w=new StreamWriter(f,writer,4096,true))w.Write(final);
   f.Position=0;
   using(var reader=new StreamReader(f,writer,false,4096,true))Check(reader.ReadToEnd()==final,"文件读回校验失败。");
  }
  using(var w=new StreamWriter(new FileStream(report,FileMode.CreateNew),new UTF8Encoding(true))){
   w.WriteLine("行号\t目标编码\t替换与待处理字符");
   foreach(string entry in log)w.WriteLine(entry.Replace("  ","\t"));
  }
  return summary;
 }

 static string Adapt(Row r,string v,Dictionary<string,string> cache,List<string> log,ref int unresolved,Encoding enc){
  if(Fits(enc,v))return v;
  var sb=new StringBuilder();var marks=new HashSet<string>();bool bad=false;
  bool priorPinyin=false;var token=tokens.Match(v);
  for(int i=0;i<v.Length;){
   bool protect=token.Success&&token.Index==i;
   string x=protect?token.Value:v.Substring(i,char.IsSurrogatePair(v,i)?2:1);
   i+=x.Length;
   if(protect)token=token.NextMatch();
   string y,key=enc.CodePage+"|"+x;
   if(protect)y=Fits(enc,x)?x:null;
   else if(!cache.TryGetValue(key,out y))cache[key]=y=Variant(x,enc)??(enc.CodePage==932?JisFallback(x,enc):null);
   if(y==null){bad=true;marks.Add("待处理 "+Flat(x));}
   else if(y!=x)marks.Add(x+"→"+y+(y.StartsWith("U+")?"（码位）":Regex.IsMatch(y,"^[a-z]+$")?"（拼音）":""));
   bool isPinyin=y!=null&&x!=y&&Regex.IsMatch(y,"^[a-z]+$");if(priorPinyin&&isPinyin)sb.Append(' ');priorPinyin=isPinyin;sb.Append(y??x);
  }
  string result=sb.ToString();
  if(Marks(result)!=Marks(v)){bad=true;result=v;marks.Clear();marks.Add("涉及控制符，未替换");}
  if(bad)unresolved++;
  log.Add(r.id+"  CP"+enc.CodePage+"  "+string.Join("  ",marks));
  return result;
 }
 static readonly Regex numbered=new Regex(@"([A-Fa-f0-9]{12})-([0-9]{1,5})([HK])-[0-9]{6}",RegexOptions.Compiled);
 public int FixedLines,Matched;
 public string ImportInfo;
 public static Project OpenTranslation(string path,Project current,bool adapt,bool unicode=false){
  var encoding=E(path.EndsWith(".JIS.txt",StringComparison.OrdinalIgnoreCase)?932:65001);
  var first=File.ReadLines(path,encoding).FirstOrDefault(x=>!string.IsNullOrWhiteSpace(x))??"";
  var combined=Regex.Match(first,@"^([A-F0-9]{12})-EX(0|932|65001|1200|1201)(H|K)-[0-9]{6}");
  if(combined.Success){
   string prefix=combined.Value.Substring(0,combined.Length-7);
   var match=current;
   if(match==null||match.key!=prefix){
    string filename=Path.GetFileName(path);int pos=filename.IndexOf(".exe.",StringComparison.OrdinalIgnoreCase);
    Check(pos>0,"请先拖入导出这份译文的游戏 EXE。");
    string game=Path.Combine(Path.GetDirectoryName(Path.GetFullPath(path)),filename.Substring(0,pos+4));
    Check(File.Exists(game),"请先拖入对应的原始游戏 EXE。");
    long start=EmbeddedOffset(game);Check(start>=0,"未找到内嵌包。");
    match=new Project(game,int.Parse(combined.Groups[2].Value),combined.Groups[3].Value=="H",start);
   }
   Check(match.key==prefix,"本体或补丁已变化，请重新导出并核对。");
    match.Import(path,adapt,unicode);return match;
  }
  var id=numbered.Match(first);
  if(!id.Success||!new[]{0,65001,932,1200,1201}.Contains(int.Parse(id.Groups[2].Value))){
   Check(current!=null,"请先扫描对应的原文件，再导入带编号的译文。");
   current.Import(path,adapt,unicode);return current;
  }
  var key=id.Value.Substring(0,id.Length-7);
  var source=current;
  if(current==null||current.key!=key){
   source=null;
   foreach(var f in Directory.EnumerateFiles(Path.GetDirectoryName(Path.GetFullPath(path)),"*.xp3").OrderByDescending(f=>Path.GetFileName(path).StartsWith(Path.GetFileName(f)+".",StringComparison.OrdinalIgnoreCase))){
    CheckStop();
    using(var fs=File.OpenRead(f))using(var sha=SHA256.Create()){
     if(!BitConverter.ToString(sha.ComputeHash(fs)).Replace("-","").StartsWith(id.Groups[1].Value,StringComparison.OrdinalIgnoreCase))continue;
    }
    source=new Project(f,int.Parse(id.Groups[2].Value),id.Groups[3].Value=="H");break;
   }
  }
  Check(source!=null,"没有找到与编号匹配的原包。请将 TXT 放到原 XP3 同目录，或先扫描对应文件。");
  source.Import(path,adapt,unicode);
  return source;
 }
 public static bool LooksLikeTranslation(string path){
  if(!path.EndsWith(".txt",StringComparison.OrdinalIgnoreCase))return false;
  using(var f=File.OpenRead(path)){
   byte[] b=new byte[512];int n=f.Read(b,0,b.Length);
   var first=Encoding.ASCII.GetString(b,0,n).Split('\n')[0];return numbered.IsMatch(first)||Regex.IsMatch(first,@"[A-F0-9]{12}-EX\d+[HK]-\d{6}");
  }
 }
 public int Import(string path,bool adapt=false,bool unicode=false){
  Check(!unicode||(xp&&!embedded),"原生中文仅用于独立 XP3 的引擎中文化，不支持当前资源。");
  Check(!unicode||!binary,"二进制等长回写不支持原生中文。");
  Native=false;
  if(parallelText){
   var v=ReadLinesStrict(path);
   if(!v.Any(t=>Regex.IsMatch(t,@"^[0-9a-fA-F]{12}-\S+-\d{6}\t"))){LoadLines(v);return rows.Count(r=>r.cn!=null);}
   adapt=false;
  }
  var cache=new Dictionary<string,string>();var log=new List<string>();int unresolved=0;
  int fixedCount=0;var repairs=new List<string>();var dict=rows.ToDictionary(r=>r.id);var changes=new Dictionary<Row,string>();int line=0;
  foreach(var s in File.ReadLines(path,E(path.EndsWith(".JIS.txt",StringComparison.OrdinalIgnoreCase)?932:65001))){
   line++;if(string.IsNullOrWhiteSpace(s))continue;
   Row r=null;string value;
   var ids=embedded?Regex.Matches(s,Regex.Escape(key)+@"-\d{6}"):numbered.Matches(s);int sep=s.IndexOf('\t');
   if(ids.Count>1)throw new InvalidDataException("第 "+line+" 行有多个编号，无法确定对应关系。");
   if(sep>0&&dict.TryGetValue(s.Substring(0,sep),out r))value=s.Substring(sep+1);
   else{
    Check(ids.Count==1&&dict.TryGetValue(ids[0].Value,out r),"第 "+line+" 行缺少有效编号或与当前资源不匹配。");
    var m=ids[0];fixedCount++;
    if(m.Index>0&&!string.IsNullOrWhiteSpace(s.Substring(0,m.Index)))repairs.Add("请核对 "+r.id.Substring(r.id.Length-6)+"（编号移位）");
    value=m.Index==0?s.Substring(m.Length).TrimStart(' ','　','\t'):s.Remove(m.Index,m.Length).Trim();
   }
   Check(!changes.ContainsKey(r),"重复编号 "+r.id);
   var v=Unflat(value);Check(!string.IsNullOrWhiteSpace(v)&&!v.Contains("\0"),"空译文 "+r.id);
   Check(Marks(v)==Marks(r.src),"标记或换行不符 "+r.id+"  "+r.location);
   if(v!=r.src&&adapt)v=Adapt(r,v,cache,log,ref unresolved,TxtOnly?E(936):r.enc);
   if(v!=r.src&&!adapt&&!unicode){
    try{var a=r.enc.GetBytes(v);Check(r.enc.GetString(a)==v,"编码转换丢字 "+r.id);
    if(binary)Check(a.Length==r.len,r.id+" 需 "+r.len+" 字节，实际 "+a.Length+"。");}
    catch(EncoderFallbackException){throw new Exception(r.id+" 的译文不能用 "+r.enc.WebName+" 表示，请改用该编码可用的字；或勾选「防乱码替换」后重新导入。");}
   }
   changes.Add(r,v);
  }
  Check(changes.Count>0,"没有可用的编号行。");
  foreach(var r in rows)if(!parallelText||changes.ContainsKey(r))r.cn=changes.ContainsKey(r)&&changes[r]!=r.src?changes[r]:null;
  FixedLines=fixedCount;Matched=changes.Count;
  ImportInfo="匹配 "+Matched+" / "+rows.Count+" 条，修复格式 "+FixedLines+" 行，换字 "+log.Count+" 行（含拼音 "+log.Count(x=>x.Contains("（拼音）"))+" 行）。"+string.Join(" ",repairs.Take(4));
  log.InsertRange(0,repairs);
  if(unicode){log.Clear();Replacements=log;Unresolved=0;ImportInfo+=" 原生中文：完整 Unicode 已保留，未做防乱码替换。";}
  else{Replacements=log;Unresolved=unresolved;}
  Native=unicode;
  return rows.Count(r=>r.cn!=null);
 }
 byte[] Build(Doc d){
  if(binary){
   var a=(byte[])d.raw.Clone();
   foreach(var r in d.rows)if(r.cn!=null)r.enc.GetBytes(r.cn).CopyTo(a,r.pos);
   return a;
  }
  var sb=new StringBuilder();int prev=0;
  foreach(var r in d.rows)if(r.cn!=null){
   if(d.ks)Check(!Regex.IsMatch(r.cn,@"^\s*[;*@]|[\[\]]"),"译文含脚本指令 "+r.id);
   if(plain)Check(Dialogue(r.cn)&&!Regex.IsMatch(r.cn,@"[\x00-\x1f]"),"未知格式译文含控制符或指令 "+r.id);
   sb.Append(d.text,prev,r.pos-prev);sb.Append(d.json?Json().Serialize(r.cn):r.cn);prev=r.pos+r.len;
  }
  sb.Append(d.text,prev,d.text.Length-prev);string s=sb.ToString();
  if(d.json)Json().DeserializeObject(s);
  if(d.ks)Check(Marks(d.text)==Marks(s),"脚本控制符发生变化 "+d.name);
  return d.raw.Take(d.bom).Concat(d.enc.GetBytes(s)).ToArray();
 }
 public int Filled,Kept,Adjusted;
 public string LastCopy;
 static byte StoreChar(int v){return (byte)((v<<2)|(v>>6));}
 static int ReadChar(byte b){return (b>>2)|((b&3)<<6);}
 static readonly Encoding Chinese=E(936);
 static byte[] EncodeLine(string s,int cells){
  Check(s.Length<=cells,"超过原位容量");
  var result=new byte[cells*2];
  for(int i=0;i<cells;i++){
   char ch=i<s.Length?s[i]:' ';
   int a=127,b=ch;
   if(ch>126){
    var pair=Chinese.GetBytes(ch.ToString());
    Check(pair.Length==2&&Chinese.GetString(pair)==ch.ToString(),"GBK 无法表示字符");
    a=pair[0];b=pair[1];
   }else Check(ch>=32,"包含控制字符");
   result[2*i]=StoreChar(a);result[2*i+1]=StoreChar(b);
  }
  return result;
 }
 static string DecodeLine(byte[] b,Row r){
  var text=new StringBuilder();var pair=new byte[2];
  for(int j=r.pos;j<r.pos+r.len;j+=2){
   pair[0]=(byte)ReadChar(b[j]);pair[1]=(byte)ReadChar(b[j+1]);
   if(pair[0]==127)text.Append((char)pair[1]);else text.Append(Chinese.GetString(pair));
  }
  return text.ToString().TrimEnd(' ');
 }
 string Adjust(Row r){
  if(hash!=OriginalPack)return r.cn;
  switch(r.id.Substring(r.id.Length-6)){
   case "000257":if(r.cn=="“ gulp.”")return "“咕咚。”";break;
   case "001473":if(r.cn=="面对这 상황的滑稽感，我们俩都笑了。")return "这情景实在滑稽，我们俩都笑了。";break;
   case "005276":if(r.cn=="鲁米似乎并不在意马萨约şi要说的话。")return "鲁米似乎根本不在意正义说什么。";break;
   case "011893":if(r.cn=="“N-Natsuki！！！”")return "“夏、夏树！！”";break;
  }
  return r.cn;
 }
 public void WriteIsf(string path){
  Check(canFill&&isf&&rows.Any(x=>x.cn!=null),"请先导入带编号的 ISF 译文。");
  Check(!File.Exists(path)&&!File.Exists(path+".report.tsv"),"输出已存在，换一个新目录。");
  byte[] src=docs.Single().raw;
  Check(Hash(src)==hash&&Hash(File.ReadAllBytes(file))==hash,"原始 ISF 已改变，请重新扫描。");
  byte[] data=(byte[])src.Clone();
  Filled=Kept=Adjusted=0;
  var report=new List<string>{"编号\t脚本位置\t状态\t原文容量\t译文长度\t实际文本"};
  var expected=new Dictionary<int,string>();
  int end=0;
  foreach(var r in rows){
   Check(r.pos>=end&&r.len==r.src.Length*2&&src[r.pos+r.len]==0&&src[r.pos+r.len+1]==0&&DecodeLine(src,r)==r.src.TrimEnd(' '),"记录边界不符 "+r.id);
   end=r.pos+r.len+2;
   string v=Adjust(r);string why=null;byte[] line=null;
   if(v==null)why="未提供改动";
   else if(v.Length>r.src.Length)why="超过容量";
   else if(Regex.IsMatch(v,@"[\x00-\x1f]"))why="控制字符";
   else try{line=EncodeLine(v,r.src.Length);}catch(EncoderFallbackException){why="GBK 不支持";}catch(InvalidDataException ex){why=ex.Message;}
   if(line!=null){
    line.CopyTo(data,r.pos);Filled++;expected[r.pos]=v.TrimEnd(' ');
    if(v!=r.cn){Adjusted++;why="修正并写入";}
   }else Kept++;
   if(why!=null)report.Add(r.id+"\t"+r.location+"\t"+why+"\t"+r.src.Length+"\t"+(r.cn??"").Length+"\t"+Flat(line==null?r.src:v));
  }
  Check(Filled>0,"没有可写入的译文。请核对编码与长度。");
  using(var f=new FileStream(path,FileMode.CreateNew,FileAccess.Write))f.Write(data,0,data.Length);
  byte[] read=File.ReadAllBytes(path);Check(read.Length==src.Length,"回读长度错误");
  int prev=0;
  foreach(var r in rows){
   string v;if(!expected.TryGetValue(r.pos,out v))continue;
   for(;prev<r.pos;prev++)Check(read[prev]==src[prev],"非文本区域变化");
   Check(DecodeLine(read,r)==v,"译文读回不一致 "+r.id);prev=r.pos+r.len;
  }
  for(;prev<src.Length;prev++)Check(read[prev]==src[prev],"包尾变化");
  using(var w=new StreamWriter(new FileStream(path+".report.tsv",FileMode.CreateNew),new UTF8Encoding(true)))foreach(var s in report)w.WriteLine(s);
 }
 const string OriginalPack="49E37BC8E2007D9C4DB891D3F4A0DFF146B812A0C857B329A12A10E3977AC658";
 const string OriginalGame="8C3899D15C0AC1199FCC7242FACEAE0C608D2980BA05B8C241A52CE775BFFBD8";
 const string ChineseGame="62B26F6F7A018D554D75A3D79180AD0AA260E7078B38C99C207D710CCCB09FAE";
 byte[] ChineseDisplay(string path){
  Check(isf&&hash==OriginalPack,"该 ISF 与实测原版不匹配，请选择原始英文 ISF。");
  Check(File.Exists(path)&&new FileInfo(path).Length==1633646,"请将对应原版 Koneko_US.exe 与 ISF 放在同一目录。");
  var data=File.ReadAllBytes(path);
  Check(Hash(data)==OriginalGame,"游戏程序版本未验证，已停止。请选择未修改的对应美版。");
  data[0x61211]=3; // Built-in Chinese display mode
  data[0x57669]=0xa8;data[0x5766a]=3; // Character length uses CP936
  data[0x60da9]=134; // GB2312_CHARSET
  Encoding.ASCII.GetBytes("SimSun\0\0").CopyTo(data,0xa86c4);
  Check(Hash(data)==ChineseGame,"中文显示配置校验失败。");
  return data;
 }
 const string RKOriginal="C3F46D7E3963BE909E2CA64842754D6213D97374055FA75A93D149A0D957E1BC";
 static byte[] CompressRK(byte[] data){
  var ms=new MemoryStream();var last=new int[65536];var prev=new int[data.Length];
  int i=0;
  while(i<data.Length){
   long flag=ms.Position;ms.WriteByte(0);byte mask=0;
   for(int bit=1;bit<=128&&i<data.Length;bit<<=1){
    int best=0,where=0;
    if(i+2<data.Length){
     int j=last[data[i]*256+data[i+1]]-1;
     for(int tries=0;j>=0&&i-j<=4078&&tries<64;tries++,j=prev[j]){
      int n=0;while(n<18&&i+n<data.Length&&data[j+n]==data[i+n])n++;
      if(n>best){best=n;where=(4078+j)&4095;if(n==18)break;}
     }
    }
    if(best<3){mask|=(byte)bit;ms.WriteByte(data[i]);best=1;}
    else{ms.WriteByte((byte)where);ms.WriteByte((byte)(((where>>4)&240)|(best-3)));}
    for(int n=0;n<best;n++,i++)if(i+1<data.Length){
     int key=data[i]*256+data[i+1];prev[i]=last[key]-1;last[key]=i+1;
    }
   }
   ms.GetBuffer()[flag]=mask;
  }
  return ms.ToArray();
 }
 static byte[] RKFont(string path){
  Check(File.Exists(path)&&new FileInfo(path).Length==372736,"未找到匹配的原版 Game.exe。");
  var b=File.ReadAllBytes(path);
  Check(Hash(b)=="8B2FEB76211E92C5D8C319BCDDCDE1A7F8147AE88290973E14E7997042C7FDE8","程序版本未验证，停止回填。");
  foreach(int pos in new[]{0x3820c,0x38218,0x383f0})Encoding.ASCII.GetBytes("SimSun\0").CopyTo(b,pos);
  b[0x17b2f]=134;
  Check(Hash(b)=="670F0B4B7D04C962BDBB502E1910D90FD0439BA9BA94445DC0B3E9A39BB18F68","字体设置校验失败。");
  return b;
 }
 static string RKText(Row r){
    string value=r.cn??r.src;
    if(value=="三大科目全红点&拿到了800&&啊！？太厉害了吧！？超厉害的吧！？")value="三门主课&800全都不及格&&啊！？糟了！真的糟了！」";
    var controls=@"#0|&[0-9]{3}|&&";
    Check(Regex.Matches(value,controls).Cast<Match>().Select(m=>m.Value).SequenceEqual(Regex.Matches(r.src,controls).Cast<Match>().Select(m=>m.Value)),r.id+" 控制符不一致，请核对原文。");
    string text=Regex.Replace(value.Replace('・','·').Replace('♪','～'),controls+@"|[ -~]",m=>m.Length>1?m.Value:m.Value==" "?"　":((char)(m.Value[0]+0xfee0)).ToString());
    return text;
 }
 [System.Runtime.InteropServices.DllImport("kernel32.dll")] static extern uint GetACP();
 [System.Runtime.InteropServices.DllImport("gdi32.dll")] static extern IntPtr SelectObject(IntPtr dc,IntPtr obj);
 [System.Runtime.InteropServices.DllImport("gdi32.dll")] static extern bool DeleteObject(IntPtr obj);
 [System.Runtime.InteropServices.DllImport("gdi32.dll",CharSet=System.Runtime.InteropServices.CharSet.Unicode,ExactSpelling=true)]
 static extern uint GetGlyphIndicesW(IntPtr dc,string text,int count,[System.Runtime.InteropServices.Out]ushort[] glyphs,uint flags);
 static string MissingGlyphs(string text){
  using(var font=new Font("SimSun",16,FontStyle.Regular,GraphicsUnit.Pixel,134))
  using(var bitmap=new Bitmap(1,1))
  using(var graphics=Graphics.FromImage(bitmap)){
   Check(font.Name=="宋体"||font.Name.Equals("SimSun",StringComparison.OrdinalIgnoreCase),"本机未匹配到宋体，无法确认字形。");
   var hf=font.ToHfont();var dc=graphics.GetHdc();var old=SelectObject(dc,hf);
   try{
    var ids=new ushort[text.Length];
    Check(old!=IntPtr.Zero&&GetGlyphIndicesW(dc,text,text.Length,ids,1)==(uint)text.Length,"无法检查宋体字形。");
    return new string(text.Where((c,i)=>ids[i]==65535||ids[i]==0).ToArray());
   }finally{SelectObject(dc,old);graphics.ReleaseHdc(dc);DeleteObject(hf);}
  }
 }
 public string DisplayCheck(bool writing=false){
  Check(!writing||Unresolved==0,"仍有 "+Unresolved+" 条含无法替换的字符，请修改原译文 TXT 再导入。\n"+string.Join("\n",Replacements.Where(x=>x.Contains("待处理")||x.Contains("涉及控制符")).Take(5)));
  if(gdt)return string.Join("\n",new[]{Profile,"ScriptMagic ISF：只解密提取和另存译文 TXT，不修改游戏脚本。","文本按游戏自带的单字节假名表和 CP932 汉字解码。"});
  if(Native&&!TxtOnly&&!canFill){
   int loaded=rows.Count(r=>r.cn!=null);
   return string.Join("\n",new[]{
    Profile,
    "原生中文模式：译文保留完整 Unicode，不按 CP932/GBK 回写，也不做相似字或拼音替换。",
    loaded==0?"尚未导入译文。":"已载入 "+loaded+" 条原生中文译文。",
    "请点击顶部「引擎中文化」：程序会生成 UTF-16LE + BOM 的 additional.xp3，并修正 EXE 的字体字符集。",
    "仅适用于会自动加载 additional.xp3 且能读取 UTF-16LE BOM 脚本的 PuppetEngine / KiriKiri2 引擎。"
   });
  }
  var acp=GetACP();
  var result=new List<string>{Profile,"本进程 Windows 代码页 "+acp+"。游戏实际运行环境可能不同。"};
  if(TxtOnly&&!canFill){
   Check(!writing,"程序和脚本版本未匹配，不能套用显示修复。");
   return string.Join("\n",result)+"\n未匹配已知原版程序和脚本，仅支持译文 TXT。";
  }
  if(canFill){
   var folder=Path.GetDirectoryName(file);
   if(rk)RKFont(Path.Combine(folder,"Game.exe"));else ChineseDisplay(Path.Combine(folder,"Koneko_US.exe"));
   result.Add("已核对程序版本 · GBK 936 / 宋体 / 简体中文字符集 134");
   result.Add(rk?"RK1 · 副本调整字体和字符集，实际排版待验证。":"ISF · 副本同时调整字符长度判断和显示语言。");
   if(acp!=936)result.Add("当前系统代码页与 GBK 不同，旧游戏可能仍会乱码。");
   result.Add("直接运行新副本，不使用日文转区。");
  }else{
   var codes=rows.Select(r=>r.enc.CodePage).Distinct().ToArray();
   result.Add("保留资源原编码 "+string.Join(" / ",codes)+"。未验证引擎字体，不改程序。");
   if(codes.Contains(932))result.Add("日文 CP932 无法表示部分简体汉字。请先测试短句，不能直接换成 GBK。");
  }
  var chars=new HashSet<char>();int count=0,bad=0;var errors=new List<string>();
  var gb=E(936);
  foreach(var r in rows){
   if(r.cn==null&&!rk)continue;
   if(r.cn!=null)count++;
   try{
    string text=rk?RKText(r):isf?Adjust(r):r.cn;
    var enc=canFill?gb:r.enc;
    var bytes=enc.GetBytes(text);
    Check(enc.GetString(bytes)==text,"编码往返不一致");
    if(rk)Check(bytes.Length<=63&&!text.Any(char.IsControl),"超过 63 字节或含控制符");
    if(isf){Check(text.Length<=r.src.Length,"超过原文容量");EncodeLine(text,r.src.Length);}
    if(binary)Check(bytes.Length==r.len,"字节长度不符");
    foreach(var ch in text)if(ch>127&&!char.IsControl(ch))chars.Add(ch);
   }catch(Exception e){
    if(!(e is EncoderFallbackException||e is InvalidDataException||e is DecoderFallbackException))throw;
    bad++;if(errors.Count<5)errors.Add(r.id+" · "+(e is InvalidDataException?e.Message:"目标编码不支持"));
   }
  }
  result.Add(count==0?"未导入译文，导入后再检查译文。":"已载入 "+count+" 条译文，编码或容量问题 "+bad+" 条。");
  result.AddRange(errors);
  if(writing&&bad>0)throw new InvalidDataException(string.Join("\n",result));
  if(canFill){
   string missing=MissingGlyphs("简体中文测试"+new string(chars.ToArray()));
   result.Add(missing.Length==0?"宋体字形检查通过。":"宋体缺少字形 · "+new string(missing.Take(30).ToArray()));
   Check(!writing||missing.Length==0,string.Join("\n",result));
  }
  return string.Join("\n",result);
 }

 string MakeRK(string parent,string check){
  var font=RKFont(Path.Combine(Path.GetDirectoryName(file),"Game.exe"));
  var src=File.ReadAllBytes(file);
  Check(hash==RKOriginal&&Hash(src)==RKOriginal&&rk,"RK1 原始版本不匹配。");
  Check(Directory.Exists(parent)&&rows.Any(x=>x.cn!=null),"请选择输出目录并提供译文。");
  int count,index;Check(RKIndex(src,src.Length,out count,out index)&&count==docs.Count,"脚本索引不匹配");
  var tail=src.Skip(index).ToArray();var stream=new MemoryStream();var expected=new List<byte[]>();
  var report=new List<string>{"编号\t位置\t状态\t译文或说明"};var gb=E(936);
  Filled=Kept=Adjusted=0;
  for(int i=0;i<count;i++){
   int t=i*32;
   byte[] data=ExpandRK(src,BitConverter.ToInt32(tail,t+28),BitConverter.ToInt32(tail,t+16),BitConverter.ToInt32(tail,t+20));
   foreach(var r in docs[i].rows){
    string prefix=r.id+"\t"+r.location+"\t";
    string text=RKText(r);
    byte[] v=null;
    try{v=gb.GetBytes(text);}catch(EncoderFallbackException){}
    Check(v!=null&&gb.GetString(v)==text&&v.Length<=63&&!text.Any(char.IsControl),r.id+" 超长或不能用 GBK 编码，请校对。");
    Check(r.pos%144==1&&r.len<=63&&data[r.pos+r.len]==0&&E(932).GetString(data,r.pos,r.len)==r.src,"原文定位失败 "+r.id);
    for(int k=r.len;k<=63;k++)Check(data[r.pos+k]==0,"字段尾部有数据 "+r.id);
    Array.Clear(data,r.pos,64);v.CopyTo(data,r.pos);if(r.cn==null){Kept++;report.Add(prefix+"原文转码\t未改译文");continue;}Filled++;
    if(text!=r.cn){Adjusted++;report.Add(prefix+"排版或控制符修正\t"+Flat(text));}
   }
   var packed=CompressRK(data);expected.Add(data);
   BitConverter.GetBytes((int)stream.Position).CopyTo(tail,t+28);
   BitConverter.GetBytes(packed.Length).CopyTo(tail,t+16);stream.Write(packed,0,packed.Length);
  }
  Check(Filled>0,"没有可回填的译文。");
  BitConverter.GetBytes((int)stream.Position).CopyTo(tail,tail.Length-4);stream.Write(tail,0,tail.Length);
  string root=Path.Combine(parent,"RK1_CN"),dir=root;
  for(int i=2;Directory.Exists(dir)||File.Exists(dir);i++)dir=root+"_"+i;
  var stage=dir+".tmp-"+Guid.NewGuid().ToString("N");Directory.CreateDirectory(stage);
  string dest=Path.Combine(stage,"script.dat");
  File.WriteAllBytes(dest,stream.ToArray());
  var read=File.ReadAllBytes(dest);int n2,ix;
  Check(RKIndex(read,read.Length,out n2,out ix)&&n2==count&&read.Skip(ix).SequenceEqual(tail),"回读索引失败");
  for(int i=0;i<count;i++){
   int t=ix+i*32;
   Check(ExpandRK(read,BitConverter.ToInt32(read,t+28),BitConverter.ToInt32(read,t+16),BitConverter.ToInt32(read,t+20)).SequenceEqual(expected[i]),"回读脚本不一致 "+i);
  }
  File.WriteAllBytes(Path.Combine(stage,"Game.exe"),font);
  File.WriteAllLines(dest+".report.tsv",report,new UTF8Encoding(true));
  foreach(var name in new[]{"A.vdt","B.vdt","bgm.ovd","Im24.cdt","Im32.cdt","mk.dat","se.pdt"}){
   string from=Path.Combine(Path.GetDirectoryName(file),name);
   if(File.Exists(from))File.Copy(from,Path.Combine(stage,name));
  }
  File.WriteAllText(Path.Combine(stage,"中文显示检查.txt"),check,new UTF8Encoding(true));
  Directory.Move(stage,dir);LastCopy=dir;return dir;
 }

 public string MakeCopy(string parent){
  string check=DisplayCheck(true);
  if(rk)return MakeRK(parent,check);
  string source=Path.GetDirectoryName(file);
  Check(Directory.Exists(parent),"请选择已有输出目录。");
  var display=ChineseDisplay(Path.Combine(source,"Koneko_US.exe"));
  const string folder="CatGirlAlliance_CN_1.5";
  var dir=Path.Combine(parent,folder);
  for(int n=2;Directory.Exists(dir)||File.Exists(dir);n++)dir=Path.Combine(parent,folder+"_"+n);
  var stage=dir+".tmp-"+Guid.NewGuid().ToString("N");
  Directory.CreateDirectory(stage);
  WriteIsf(Path.Combine(stage,"ISF"));
  var target=Path.Combine(stage,"Koneko_US.exe");
  using(var stream=new FileStream(target,FileMode.CreateNew,FileAccess.Write))stream.Write(display,0,display.Length);
  Check(Hash(File.ReadAllBytes(target))==ChineseGame,"副本程序读回校验失败。");
   foreach(string name in new[]{"DATA","GGD","SE","VOICE","WMSC","LOGO.MPG","KONEKOUS.CNT","KONEKOUS.HLP","skin.skn","app.data"}){
    var from=Path.Combine(source,name);
    if(File.Exists(from))File.Copy(from,Path.Combine(stage,name),false);
   }
  File.WriteAllText(Path.Combine(stage,"中文显示检查.txt"),check,new UTF8Encoding(true));
  Directory.Move(stage,dir);LastCopy=dir;return dir;
 }


 byte[] xpIndex;
 public int FileCount,ScriptCount,ScriptLines;
 class Record{
  public int info=-1,segments=-1,checksum=-1,count;
 }
 Dictionary<string,Record> records=new Dictionary<string,Record>(StringComparer.OrdinalIgnoreCase);
 static void CopyExact(Stream src,Stream dst,long size,bool verify){
  var buf=new byte[65536];var actual=new byte[65536];
  while(size>0){
   CheckStop();int n=src.Read(buf,0,(int)Math.Min(size,buf.Length));Check(n>0,"原包数据不完整。");
   if(verify){
    int k=0;while(k<n){int m=dst.Read(actual,k,n-k);Check(m>0,"副本数据不完整。");k+=m;}
    for(int j=0;j<n;j++)if(buf[j]!=actual[j])throw new InvalidDataException("原始资源比对失败。");
   }else dst.Write(buf,0,n);
   size-=n;
  }
 }
 void SaveFullXP(string path,Dictionary<string,byte[]> changes,string source=null){
  var arc=source==null?new Archive{index=xpIndex,entries=records}:archives[source];
  var entries=arc.entries;
  long origin=arc.origin;
  string digest=source==null?hash:sources[source];
  Check(changes.Count>0,"没有待写入脚本。");
  Check(!File.Exists(path),"输出已存在，请另取文件名。");
  string temp=path+"."+Guid.NewGuid().ToString("N")+".tmp";
  var index=(byte[])arc.index.Clone();
  try{using(var src=File.OpenRead(source??file)){
   using(var sha=SHA256.Create())Check(BitConverter.ToString(sha.ComputeHash(src)).Replace("-","")==digest,"原包已变化。");
   src.Position=0;
   using(var dst=new FileStream(temp,FileMode.CreateNew,FileAccess.ReadWrite)){
    CopyExact(src,dst,src.Length,false);
    var w=new BinaryWriter(dst);
    foreach(var item in changes){
     Record rec;
     Check(entries.TryGetValue(item.Key,out rec)&&rec.info>=0&&rec.count>0&&rec.segments>=0,"缺少原脚本记录。");
     byte[] bytes=item.Value;
     long length=bytes.Length;
     BitConverter.GetBytes(length).CopyTo(index,rec.info+4);
     BitConverter.GetBytes(length).CopyTo(index,rec.info+12);
     if(rec.checksum>=0)BitConverter.GetBytes(Adler(bytes)).CopyTo(index,rec.checksum);
     for(int j=0;j<rec.count;j++){
      int seg=rec.segments+28*j;
      long start=length*j/rec.count,part=length*(j+1)/rec.count-start;
      BitConverter.GetBytes(0).CopyTo(index,seg);
      BitConverter.GetBytes(dst.Position-origin+start).CopyTo(index,seg+4);
      BitConverter.GetBytes(part).CopyTo(index,seg+12);
      BitConverter.GetBytes(part).CopyTo(index,seg+20);
     }
     w.Write(bytes);
    }
    long offset=dst.Position;
    w.Write((byte)0);w.Write((long)index.Length);w.Write(index);
    dst.Position=origin+11;w.Write(offset-origin);dst.Flush(true);
    var r=new BinaryReader(dst);
    src.Position=dst.Position=0;CopyExact(src,dst,origin,true);Check(r.ReadBytes(11).SequenceEqual(sig)&&Num(r)==offset-origin,"XP3 头部校验失败。");
    src.Position=origin+19;CopyExact(src,dst,src.Length-origin-19,true);
    dst.Position=offset;
    Check(r.ReadByte()==0&&Num(r)==index.Length&&r.ReadBytes(index.Length).SequenceEqual(index),"完整索引校验失败。");
    foreach(var item in changes){
     var rec=entries[item.Key];dst.Position=origin+BitConverter.ToInt64(index,rec.segments+4);
     Check(r.ReadBytes(item.Value.Length).SequenceEqual(item.Value),"脚本读回校验失败。");
    }
   }
  }
  File.Move(temp,path);}finally{if(File.Exists(temp))File.Delete(temp);}
 }

 public void Save(string path,bool delta=false){
  Check(!rk,"RK1 请使用中文回填。");
  Check(!gdt,"ScriptMagic ISF 只支持另存译文 TXT，不能直接回写资源。");
  DisplayCheck(true);
  if(isf){Check(canFill,"未匹配可回填的游戏版本。");WriteIsf(path);return;}
  Check(rows.Any(r=>r.cn!=null),"没有改动。");
  if(embedded){
   Check(!Directory.Exists(path)&&!File.Exists(path),"请选择新的输出目录。");
   foreach(var kv in sources)Check(Fingerprint(kv.Key)==kv.Value,"本体或补丁有变化，请重新扫描。");
   Check(!File.Exists(Path.Combine(Path.GetDirectoryName(file),NextPatch)),"目录已有新补丁，请重新扫描 EXE。");
   var changed=docs.Where(d=>d.rows.Any(r=>r.cn!=null)).GroupBy(d=>owners[d]).ToDictionary(g=>g.Key,g=>g.ToDictionary(d=>internalNames[d],d=>Build(d)));
   var stage=path+".tmp-"+Guid.NewGuid().ToString("N");
   Directory.CreateDirectory(stage);
   try{
    foreach(var kv in sources){
     var target=Path.Combine(stage,Path.GetFileName(kv.Key));
     if(changed.ContainsKey(kv.Key))SaveFullXP(target,changed[kv.Key],kv.Key);
     else{File.Copy(kv.Key,target);Check(Fingerprint(target)==kv.Value,"未修改文件校验失败。");}
    }
    Directory.Move(stage,path);
   }finally{
    if(Directory.Exists(stage)){
     foreach(var name in sources.Keys)File.Delete(Path.Combine(stage,Path.GetFileName(name)));
     Directory.Delete(stage);
    }
   }
   return;
  }else Check(Fingerprint(file)==hash,"原文件有变化，请重新扫描。");
  var edits=xp?docs.Where(d=>d.rows.Any(r=>r.cn!=null)).ToDictionary(d=>d.name,d=>Build(d)):null;
  if(xp&&!delta){SaveFullXP(path,edits);return;}
  var output=xp?Pack(edits):Build(docs.First());
  using(var f=new FileStream(path,FileMode.CreateNew,FileAccess.ReadWrite)){
   f.Write(output,0,output.Length);f.Flush(true);f.Position=0;
   using(var h=SHA256.Create())Check(BitConverter.ToString(h.ComputeHash(f)).Replace("-","")==Hash(output),"写入校验失败。");
  }
 }

 static byte[] sig={88,80,51,13,10,32,10,26,139,103,1};
 static long Num(BinaryReader r){long n=r.ReadInt64();Check(n>=0,"XP3 长度无效");return n;}
 static byte[] Block(BinaryReader r,long at,long packed,long size,bool zip){
  Check(size<=64*1024*1024&&packed<=68000000&&at<=r.BaseStream.Length-packed,"XP3 区块过大或越界");
  r.BaseStream.Position=at;var b=r.ReadBytes((int)packed);
  if(!zip){Check(size==packed,"XP3 大小不符");return b;}
  Check(b.Length>6,"压缩数据不完整");
  using(var z=new DeflateStream(new MemoryStream(b,2,b.Length-6),CompressionMode.Decompress)){
   byte[] a=new byte[size];int p=0;
   while(p<a.Length){int n=z.Read(a,p,a.Length-p);Check(n>0,"解压不完整");p+=n;}
   Check(z.ReadByte()==-1&&Adler(a)==((uint)b[b.Length-4]<<24|(uint)b[b.Length-3]<<16|(uint)b[b.Length-2]<<8|b[b.Length-1]),"XP3 压缩数据校验失败");return a;
  }
 }
 static string Tag(BinaryReader r){return Encoding.ASCII.GetString(r.ReadBytes(4));}
 void ReadXP(string path,long offset){
  using(var f=new BinaryReader(File.OpenRead(path))){
   f.BaseStream.Position=offset;
   Check(f.ReadBytes(11).SequenceEqual(sig),"不是标准独立 XP3 文件。");
    long at=Num(f);f.BaseStream.Position=checked(at+offset);
    var indexData=new MemoryStream();int indexChunks=0;
    for(;;){
     int indexFlag=f.ReadByte();Check(indexFlag>=0,"XP3 索引头不完整。");
     int method=indexFlag&7;
     if(method==1){
      long packed=Num(f),size=Num(f);
      Check(indexData.Length+size<=128L*1024*1024,"XP3 解压索引过大。");
      var block=Block(f,f.BaseStream.Position,packed,size,true);
      indexData.Write(block,0,block.Length);
     }else if(method==0){
      long size=Num(f);Check(size>=0&&indexData.Length+size<=128L*1024*1024,"XP3 原始索引过大。");
      var block=f.ReadBytes(checked((int)size));Check(block.Length==size,"XP3 原始索引不完整。");
      indexData.Write(block,0,block.Length);
     }else throw new InvalidDataException("暂不支持此 XP3 索引压缩方式。");
     indexChunks++;
     if((indexFlag&0x80)==0)break;
     Check(indexChunks<64,"XP3 续接索引段过多。");
     long next=Num(f);Check(next>=0&&checked(next+offset)<f.BaseStream.Length,"XP3 续接索引偏移无效。");
     f.BaseStream.Position=checked(next+offset);
    }
    xpIndex=indexData.ToArray();
   var r=new BinaryReader(new MemoryStream(xpIndex));
   var st=r.BaseStream;long total=0;var names=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
   while(st.Position<st.Length){
    CheckStop();string kind=Tag(r);long len=Num(r);Check(len<=st.Length-st.Position,"索引越界");long end=st.Position+len;
    if(kind!="File"){st.Position=end;continue;}
    FileCount++;var rec=new Record();string name=null;uint protection=0;var seg=new List<long[]>();uint? sum=null;
    while(st.Position<end){
     string tag=Tag(r);long l=Num(r);Check(l<=end-st.Position,"索引字段越界");long next=st.Position+l;
     if(tag=="info"){
      Check(rec.info<0,"重复 info");rec.info=(int)st.Position;protection=r.ReadUInt32();Num(r);Num(r);int count=r.ReadUInt16();
      name=E(1200).GetString(r.ReadBytes(count*2));
     }else if(tag=="segm"){
      Check(rec.segments<0,"重复 segm");rec.segments=(int)st.Position;rec.count=(int)(l/28);
      Check(l%28==0,"分段无效");
      while(st.Position<next)seg.Add(new long[]{r.ReadUInt32(),Num(r),Num(r),Num(r)});
     }else if(tag=="adlr"){Check(rec.checksum<0,"重复 adlr");rec.checksum=(int)st.Position;sum=r.ReadUInt32();}
     Check(st.Position<=next,"XP3 字段损坏");st.Position=next;
    }
    if(embedded&&name!=null&&!name.EndsWith(".ks",StringComparison.OrdinalIgnoreCase))continue;
    if(name==null||!Regex.IsMatch(name,@"\.(ks|snr|json|txt|tsv)$",RegexOptions.IgnoreCase))continue;
    Check(!name.Contains("..")&&!name.Contains(":")&&!Regex.IsMatch(name,@"^[/\\]|[\x00-\x1f]")&&names.Add(name),"无效或重复的内部路径");
    records.Add(name,rec);
    if(protection!=0||seg.Count==0||seg.Any(x=>x[0]>1)){notes.Add(name+" 受保护或分段不支持");continue;}
    total+=seg.Sum(x=>x[2]);Check(total<=128*1024*1024,"可扫描脚本总量超过 128 MiB");
    try{
     using(var ms=new MemoryStream()){
      foreach(var x in seg){var a=Block(f,checked(x[1]+offset),x[3],x[2],x[0]==1);ms.Write(a,0,a.Length);}
      var b=ms.ToArray();Check(!sum.HasValue||sum.Value==Adler(b),"数据校验失败");
      TextDoc(new Doc{name=name,raw=b});
     }
    }catch(Exception e){notes.Add(name+"  "+e.Message);}
   }
  }
 }
 static uint Adler(byte[] b){uint a=1,d=0;foreach(byte x in b){a=(a+x)%65521;d=(d+a)%65521;}return d*65536+a;}
 static void Header(BinaryWriter w,string s,long n){w.Write(Encoding.ASCII.GetBytes(s));w.Write(n);}
 static byte[] Pack(Dictionary<string,byte[]> items){
  var data=new MemoryStream();var index=new MemoryStream();var w=new BinaryWriter(data);var i=new BinaryWriter(index);
  w.Write(sig);w.Write(0L);
  foreach(var kv in items){
   byte[] name=E(1200).GetBytes(kv.Key);long n=kv.Value.Length;
   Header(i,"File",90+name.Length);Header(i,"info",22+name.Length);
   i.Write(0);i.Write(n);i.Write(n);i.Write((ushort)(name.Length/2));i.Write(name);
   Header(i,"segm",28);i.Write(0);i.Write(data.Position);i.Write(n);i.Write(n);
   Header(i,"adlr",4);i.Write(Adler(kv.Value));w.Write(kv.Value);
  }
  long at=data.Position;w.Write((byte)0);w.Write(index.Length);w.Write(index.ToArray());data.Position=11;w.Write(at);return data.ToArray();
 }
 static readonly byte[] EngineFontCallOld={0x8B,0x45,0xFC,0x8A,0x40,0x1A,0x88,0x45,0xD7};
 static readonly byte[] EngineFontCallNew={0x8B,0x45,0xFC,0xC6,0x45,0xD7,0x86,0x90,0x90};
 static readonly byte[] EngineFontCtorOld={0xC6,0x43,0x14,0x00,0xC6,0x43,0x15,0x00,0xC6,0x43,0x16,0x00,0xC6,0x43,0x17,0x80};
 static int FindBytes(byte[] data,byte[] pattern){
  for(int i=0;i<=data.Length-pattern.Length;i++){
   bool same=true;for(int j=0;j<pattern.Length;j++)if(data[i+j]!=pattern[j]){same=false;break;}
   if(same)return i;
  }
  return -1;
 }
 static int CountBytes(byte[] data,byte[] pattern){
  int count=0;
  for(int i=0;i<=data.Length-pattern.Length;){
   int found;
   if(FindBytesAt(data,pattern,i,out found)){count++;i=found+pattern.Length;}else break;
  }
  return count;
 }
 static bool FindBytesAt(byte[] data,byte[] pattern,int start,out int found){
  for(int i=start;i<=data.Length-pattern.Length;i++){
   bool same=true;for(int j=0;j<pattern.Length;j++)if(data[i+j]!=pattern[j]){same=false;break;}
   if(same){found=i;return true;}
  }
  found=-1;return false;
 }
 static int CountOccurrences(string text,string value){
  int count=0,at=0;
  while((at=text.IndexOf(value,at,StringComparison.Ordinal))>=0){count++;at+=value.Length;}
  return count;
 }
 public static List<string> EngineExeCandidates(string folder){
  var list=new List<string>();
  if(string.IsNullOrEmpty(folder)||!Directory.Exists(folder))return list;
  foreach(string path in Directory.EnumerateFiles(folder,"*.exe",SearchOption.TopDirectoryOnly)){
   try{
    var b=File.ReadAllBytes(path);
    if(b.Length<2||b[0]!=(byte)'M'||b[1]!=(byte)'Z')continue;
    if(CountBytes(b,EngineFontCallOld)==1&&CountBytes(b,EngineFontCtorOld)==1)list.Add(path);
   }catch(IOException){}catch(UnauthorizedAccessException){}
  }
  return list.OrderBy(x=>x,StringComparer.OrdinalIgnoreCase).ToList();
 }
 internal static Dictionary<string,byte[]> ReadAllXP(string path){
  var files=new Dictionary<string,byte[]>(StringComparer.OrdinalIgnoreCase);
  using(var f=new BinaryReader(File.OpenRead(path))){
   Check(f.ReadBytes(11).SequenceEqual(sig),"不是标准独立 XP3 文件。");
   long at=Num(f);f.BaseStream.Position=checked(at);
   var indexData=new MemoryStream();int indexChunks=0;
   for(;;){
    int indexFlag=f.ReadByte();Check(indexFlag>=0,"XP3 索引头不完整。");
    int method=indexFlag&7;
    if(method==1){
     long packed=Num(f),size=Num(f);
     Check(indexData.Length+size<=128L*1024*1024,"XP3 解压索引过大。");
     var block=Block(f,f.BaseStream.Position,packed,size,true);
     indexData.Write(block,0,block.Length);
    }else if(method==0){
     long size=Num(f);Check(size>=0&&indexData.Length+size<=128L*1024*1024,"XP3 原始索引过大。");
     var block=f.ReadBytes(checked((int)size));Check(block.Length==size,"XP3 原始索引不完整。");
     indexData.Write(block,0,block.Length);
    }else throw new InvalidDataException("暂不支持此 XP3 索引压缩方式。");
    indexChunks++;
    if((indexFlag&0x80)==0)break;
    Check(indexChunks<64,"XP3 续接索引段过多。");
    long next=Num(f);Check(next>=0&&checked(next)<f.BaseStream.Length,"XP3 续接索引偏移无效。");
    f.BaseStream.Position=checked(next);
   }
   var r=new BinaryReader(new MemoryStream(indexData.ToArray()));
   var st=r.BaseStream;var names=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
   while(st.Position<st.Length){
    CheckStop();string kind=Tag(r);long len=Num(r);Check(len<=st.Length-st.Position,"索引越界");long end=st.Position+len;
    if(kind!="File"){st.Position=end;continue;}
    string name=null;var seg=new List<long[]>();uint? sum=null;
    while(st.Position<end){
     string tag=Tag(r);long l=Num(r);Check(l<=end-st.Position,"索引字段越界");long next=st.Position+l;
     if(tag=="info"){
      r.ReadUInt32();Num(r);Num(r);int count=r.ReadUInt16();
      name=E(1200).GetString(r.ReadBytes(count*2));
     }else if(tag=="segm"){
      Check(l%28==0,"分段无效");
      while(st.Position<next)seg.Add(new long[]{r.ReadUInt32(),Num(r),Num(r),Num(r)});
     }else if(tag=="adlr")sum=r.ReadUInt32();
     Check(st.Position<=next,"XP3 字段损坏");st.Position=next;
    }
    if(name==null)continue;
    Check(!name.Contains("..")&&!name.Contains(":")&&!Regex.IsMatch(name,@"^[/\\]|[\x00-\x1f]")&&names.Add(name),"无效或重复的内部路径");
    using(var ms=new MemoryStream()){
     long total=0;
     foreach(var x in seg){
      total+=x[2];Check(total<=256L*1024*1024,"单一资源超过 256 MiB，无法生成覆盖包："+name);
      Check(x[0]<=1,"分段压缩方式不支持："+name);
      var block=Block(f,checked(x[1]),x[3],x[2],x[0]==1);ms.Write(block,0,block.Length);
     }
     var b=ms.ToArray();Check(!sum.HasValue||sum.Value==Adler(b),"数据校验失败："+name);
     files[name]=b;
    }
   }
  }
  return files;
 }
 static string DecodeEngineText(byte[] raw,string name){
  if(raw.Length>=2&&raw[0]==0xFF&&raw[1]==0xFE){try{return Encoding.Unicode.GetString(raw,2,raw.Length-2);}catch(DecoderFallbackException){}}
  if(raw.Length>=2&&raw[0]==0xFE&&raw[1]==0xFF){try{return Encoding.BigEndianUnicode.GetString(raw,2,raw.Length-2);}catch(DecoderFallbackException){}}
  if(raw.Length>=3&&raw[0]==0xEF&&raw[1]==0xBB&&raw[2]==0xBF){try{return E(65001).GetString(raw,3,raw.Length-3);}catch(DecoderFallbackException){}}
  try{return E(932).GetString(raw);}
  catch(DecoderFallbackException){throw new InvalidDataException(name+" 既不是 BOM Unicode 也不是 Shift-JIS 文本，无法安全转为 UTF-16LE。");}
 }
 static string MergeEngineText(Doc d){
  var sb=new StringBuilder();int prev=0;
  foreach(var r in d.rows)if(r.cn!=null){
   sb.Append(d.text,prev,r.pos-prev);sb.Append(d.json?Json().Serialize(r.cn):r.cn);prev=r.pos+r.len;
  }
  sb.Append(d.text,prev,d.text.Length-prev);return sb.ToString();
 }
 public string BuildEngineChinese(string outputDir,string exePath){
  Check(xp&&!embedded,"引擎中文化仅支持独立 XP3 项目。");
  Check(Native,"请先勾选「原生中文」并重新导入译文或机翻，以保留完整 Unicode 汉字。");
  Check(rows.Any(r=>r.cn!=null),"还没有导入译文，无法生成中文版引擎。");
  string dataName=Path.GetFileName(file);
  Check(!dataName.Equals("core.xp3",StringComparison.OrdinalIgnoreCase),"请打开含剧情脚本的数据 XP3，不要对 core.xp3 生成覆盖包。");
  Check(Directory.Exists(outputDir),"输出文件夹不存在。");
  Check(!Directory.EnumerateFileSystemEntries(outputDir).Any(),"输出文件夹必须为空，程序不会覆盖已有文件。");
  Check(exePath!=null&&File.Exists(exePath),"找不到游戏主程序。");
  Check(Fingerprint(file)==hash,"原包已变化，请重新扫描。");
  var exe=File.ReadAllBytes(exePath);
  Check(exe.Length>=2&&exe[0]==(byte)'M'&&exe[1]==(byte)'Z',"所选文件不是 Windows EXE。");
  int callAt=FindBytes(exe,EngineFontCallOld),ctorAt=FindBytes(exe,EngineFontCtorOld);
  Check(CountBytes(exe,EngineFontCallOld)==1&&CountBytes(exe,EngineFontCtorOld)==1,"该 EXE 没有唯一的 TJS 字体字符集补丁位置（已打过补丁或不是受支持版本）。");
  Check(callAt>=0&&ctorAt>=0,"找不到字体字符集补丁位置。");
  var patched=(byte[])exe.Clone();
  Array.Copy(EngineFontCallNew,0,patched,callAt,EngineFontCallNew.Length);
  patched[ctorAt+EngineFontCtorOld.Length-1]=0x86;
  var ctorNew=(byte[])EngineFontCtorOld.Clone();ctorNew[ctorNew.Length-1]=0x86;
  Check(patched.Length==exe.Length&&CountBytes(patched,EngineFontCallOld)==0&&CountBytes(patched,EngineFontCallNew)==1&&CountBytes(patched,ctorNew)==1,"EXE 字体字符集补丁校验失败。");
  string folder=Path.GetDirectoryName(file),self=Path.GetFullPath(file),core=Path.Combine(folder,"core.xp3");
  var sources=new List<KeyValuePair<string,bool>>();
  if(File.Exists(core)&&!string.Equals(Path.GetFullPath(core),self,StringComparison.OrdinalIgnoreCase))sources.Add(new KeyValuePair<string,bool>(core,false));
  sources.Add(new KeyValuePair<string,bool>(self,true));
  var docsByName=new Dictionary<string,Doc>(StringComparer.OrdinalIgnoreCase);
  foreach(var d in docs)docsByName[d.name]=d;
  var overrides=new Dictionary<string,byte[]>(StringComparer.OrdinalIgnoreCase);
  int coreFiles=0,dataFiles=0,skipped=0,zero=0,duplicates=0,fontFaces=0;
  foreach(var item in sources){
   var all=ReadAllXP(item.Key);if(item.Value)dataFiles=all.Count;else coreFiles=all.Count;
   foreach(var kv in all){
    string flat=Path.GetFileName(kv.Key.Replace('\\','/'));
    string ext=Path.GetExtension(flat).ToLowerInvariant();
    if(ext!=".tjs"&&ext!=".ini"&&ext!=".snr"&&ext!=".ks"){skipped++;continue;}
    if(overrides.ContainsKey(flat))duplicates++;
    if(kv.Value.Length==0){overrides[flat]=new byte[0];zero++;continue;}
    string text=DecodeEngineText(kv.Value,flat);
    Doc doc;
    if(item.Value&&docsByName.TryGetValue(kv.Key,out doc)&&doc.rows.Any(r=>r.cn!=null))text=MergeEngineText(doc);
    if(ext==".tjs"){
     int n=CountOccurrences(text,"\"ＭＳ ゴシック\"");
     if(n>0){text=text.Replace("\"ＭＳ ゴシック\"","\"SimHei\"");fontFaces+=n;}
    }
    var bytes=new byte[2+Encoding.Unicode.GetByteCount(text)];
    bytes[0]=0xFF;bytes[1]=0xFE;Encoding.Unicode.GetBytes(text,0,text.Length,bytes,2);
    overrides[flat]=bytes;
   }
  }
  Check(overrides.Count>0,"没有可写入覆盖包的文本资源。");
  string stem=Path.GetFileNameWithoutExtension(exePath);
  if(stem.EndsWith("_chs",StringComparison.OrdinalIgnoreCase))stem=stem.Substring(0,stem.Length-4);
  string chsName=stem+"_chs.exe";
  string addPath=Path.Combine(outputDir,"additional.xp3"),exeOutPath=Path.Combine(outputDir,chsName);
  File.WriteAllBytes(addPath,Pack(overrides));
  File.WriteAllBytes(exeOutPath,patched);
  var readBack=ReadAllXP(addPath);
  Check(readBack.Count==overrides.Count&&overrides.All(kv=>readBack.ContainsKey(kv.Key)&&readBack[kv.Key].SequenceEqual(kv.Value)),"additional.xp3 回读校验失败。");
  Check(File.ReadAllBytes(exeOutPath).SequenceEqual(patched),"中文版 EXE 回读校验失败。");
  var rb=new StringBuilder();
  rb.AppendLine("GameTextLab 引擎中文化补丁");
  rb.AppendLine("生成时间："+DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss"));
  rb.AppendLine("游戏主程序："+Path.GetFileName(exePath)+" → "+chsName);
  rb.AppendLine("数据来源："+dataName+(File.Exists(core)?" + core.xp3":"（未找到 core.xp3）"));
  rb.AppendLine("覆盖包：additional.xp3 · "+overrides.Count+" 个文件（core "+coreFiles+" / data "+dataFiles+"，跳过非文本 "+skipped+"，零字节保留 "+zero+"，同名后包覆盖 "+duplicates+"）");
  rb.AppendLine("文本编码：UTF-16LE + BOM（"+overrides.Count(x=>x.Value.Length==0)+" 个零字节文件保持为空）");
  rb.AppendLine("字体名称：\"ＭＳ ゴシック\" → \"SimHei\"，共 "+fontFaces+" 处");
  rb.AppendLine("字体字符集：SHIFTJIS_CHARSET(128) → GB2312_CHARSET(134)，EXE 两处补丁，文件长度不变");
  rb.AppendLine("已导入译文："+rows.Count(r=>r.cn!=null)+" / "+rows.Count+" 条；未翻译行保持原文");
  rb.AppendLine();
  rb.AppendLine("使用方法");
  rb.AppendLine("1. 关闭游戏。备份游戏目录中已有的 additional.xp3（如果有）。");
  rb.AppendLine("2. 将本文件夹中的 additional.xp3 和 "+chsName+" 复制到游戏主程序所在的游戏目录。");
  rb.AppendLine("3. 运行 "+chsName+"。覆盖包中的 UTF-16LE 文本会覆盖原 CP932 脚本，字体字符集按简体中文准备。");
  rb.AppendLine("4. 不要删除原来的 data.xp3、core.xp3 等资源包；本方案只新增覆盖包和中文版 EXE。");
  rb.AppendLine();
  rb.AppendLine("适用范围");
  rb.AppendLine("这是 PuppetEngine / KiriKiri 2（TJS）一族的方案：引擎需能按 BOM 读取 UTF-16LE 脚本，并且启动脚本会自动加载 additional.xp3。");
  rb.AppendLine("野外学習1/2 的 startup.tjs 已原生登记 additional.xp3。其它引擎、其它版本 EXE 或没有字体字符集补丁模式的程序不在本转换范围内。");
  rb.AppendLine("系统区域设置、显卡兼容和游戏白屏是独立问题，本补丁不改变它们。");
  File.WriteAllText(Path.Combine(outputDir,"引擎中文化说明.txt"),rb.ToString(),new UTF8Encoding(true));
  return rb.ToString();
 }
}

class FileSearch{
 public Project Direct;
 public GameScan Nearby;
 public string Reason;
 public FileSearch(string path,int cp,bool include){
  path=Path.GetFullPath(path);
  if(Path.GetExtension(path).Equals(".exe",StringComparison.OrdinalIgnoreCase)){
   long embedded=Project.EmbeddedOffset(path);
   if(embedded>=0){Direct=new Project(path,cp,include,embedded);return;}
   Reason="已搜索启动程序所在目录及子目录";
   Nearby=new GameScan(Path.GetDirectoryName(path),true,cp,include,path);
   Direct=Nearby.Verified;
   return;
  }
  try{
   bool media=false;
   using(var f=File.OpenRead(path)){
    byte[] head=new byte[8];int n=f.Read(head,0,8);
    string tag=Encoding.ASCII.GetString(head,0,n);
    media=tag.StartsWith("OggS")||tag.StartsWith("_BM")||tag.StartsWith("RIFF")||
     tag.StartsWith("GIF8")||(n>=4&&head[0]==137&&tag.Substring(1,3)=="PNG")||
     (n>=3&&head[0]==255&&head[1]==216&&head[2]==255);
   }
   if(Project.Sec(path))throw new InvalidDataException(Project.SecMessage);
   if(media&&!Project.HasRK(path))Reason="识别为音视频或图片资源";
   else{
    Direct=new Project(path,cp,include);
    if(Direct.rows.Count>0&&(!Direct.binary||Direct.plain))return;
    if(Direct.rows.Count==0){Direct=null;Reason="未匹配到原文";}
    else Reason="仅找到 "+Direct.rows.Count+" 条未确认的二进制候选";
   }
  }catch(Exception e){
   if(!(e is IOException||e is UnauthorizedAccessException||e is InvalidDataException||e is ArgumentException||e is InvalidOperationException||e is FormatException||e is OverflowException||e is NotSupportedException))throw;
   if(e.Message==Project.SecMessage)throw;
   Reason="无法直接解析 · "+e.Message;
  }
  Nearby=new GameScan(Path.GetDirectoryName(path),true,cp,include,path);
  if(Nearby.Paths.Count==0&&Direct!=null){Nearby=null;return;}
  if(Nearby.Verified!=null)Direct=Nearby.Verified;
 }
}

class GameScan{
 public string Info;
 public Project Verified;
 public GameScan(string root):this(root,false){}
 static bool Inspect(string ext){
  return !Regex.IsMatch(ext,@"^\.(exe|dll|png|bmp|jpg|jpeg|gif|mp3|wav|ogg|mp4|webm|ttf|otf|suf|sav|js|css|html|pdb|log|zip|7z)$");
 }
  public List<string> Paths=new List<string>(), Labels=new List<string>(), Sec5Paths=new List<string>();
 public GameScan(string root,bool probe,int cp=0,bool include=false,string exclude=null){
  var hints=new List<string>();
  var hits=new List<Tuple<int,string,string>>();
  var queue=new Queue<Tuple<string,int>>();queue.Enqueue(Tuple.Create(root,0));
  int seen=0,skipped=0,sampleBudget=16777216;bool limit=false;
  while(queue.Count>0&&!limit){
   var node=queue.Dequeue();string dir=node.Item1;
   try{
    if(File.Exists(Path.Combine(dir,"UnityPlayer.dll"))||File.Exists(Path.Combine(dir,"globalgamemanagers")))hints.Add("Unity");
    if(File.Exists(Path.Combine(dir,"rpg_core.js")))hints.Add("RPG Maker MV");
    if(File.Exists(Path.Combine(dir,"rmmz_core.js")))hints.Add("RPG Maker MZ");
    if(File.Exists(Path.Combine(dir,"tyrano.js")))hints.Add("TyranoScript");
    foreach(var f in Directory.EnumerateFileSystemEntries(dir)){
     Project.CheckStop();if(++seen>15000){limit=true;break;}
     if(string.Equals(f,exclude,StringComparison.OrdinalIgnoreCase))continue;
     var a=File.GetAttributes(f);if((a&FileAttributes.ReparsePoint)!=0)continue;
     string name=Path.GetFileName(f),ext=Path.GetExtension(f).ToLowerInvariant();
     if((a&FileAttributes.Directory)!=0){
      if(!Regex.IsMatch(name,@"^(save(data)?|saves|node_modules|\.git|CatGirlAlliance_CN.*|RK1_CN(_[0-9]+)?|RK1_CN.*[.]tmp-.*|.*_sas5proj(_[0-9]{8}_[0-9]{6}(_[0-9]+)?)?)$",RegexOptions.IgnoreCase))queue.Enqueue(Tuple.Create(f,node.Item2+1));
      continue;
     }
     if(ext==".rpa"||ext==".rpy"||ext==".rpyc")hints.Add("Ren'Py");
     if(ext==".pck")hints.Add("可能为 Godot");
     if(ext==".rgss3a")hints.Add("RPG Maker VX Ace");
     if(name.EndsWith(".JIS.txt",StringComparison.OrdinalIgnoreCase)||name.EndsWith(".换字.txt",StringComparison.OrdinalIgnoreCase)||name.EndsWith(".review.tsv",StringComparison.OrdinalIgnoreCase)||name=="中文显示检查.txt"||name.EndsWith(".report.tsv",StringComparison.OrdinalIgnoreCase)||name.Contains("机翻")||name.EndsWith(".校对.txt",StringComparison.OrdinalIgnoreCase)||name.EndsWith(".日文.txt",StringComparison.OrdinalIgnoreCase)||name.EndsWith(".英文.txt",StringComparison.OrdinalIgnoreCase))continue;
     if(Regex.IsMatch(name,@"(^|[_. -])(licen[sc]e|readme|changelog|credits)([_. -]|$)",RegexOptions.IgnoreCase)&&ext==".txt")continue;
     int rank=9;string kind=null;
     if(!Inspect(ext))continue;
      if(Project.Sec(f)){
       rank=0;kind="SAS5 / SEC5 文本（自动用 SAS5 文本工具打开）";hints.Add(Project.SecMessage);
       if(ext==".sec5")Sec5Paths.Add(Path.GetFullPath(f));
      }
     else if(Project.HasRK(f)){
      rank=0;kind="RK1 脚本候选";
      if(probe&&new FileInfo(f).Length<=16777216&&Verified==null){
       try{
        var sample=new Project(f,0,false);
        if(sample.rk&&sample.lines>0){Verified=sample;kind="RK1 · "+sample.lines+" 条日文正文";hints.Add("RK1");}
       }catch(IOException){}catch(InvalidDataException){}catch(UnauthorizedAccessException){}
      }
     }
      else if(Project.IsGdtPack(f)){rank=0;kind="ScriptMagic ISF 剧情包";}
      else if(Project.IsScriptPack(f)){rank=0;kind="ISF 剧情包";}
     else if(Project.IsXP(f)){rank=1;kind="XP3 资源包";}
      else if(ext==".ks"){rank=2;kind="KS 脚本";}
      else if(ext==".snr"){rank=2;kind="SNR 脚本";}
     else if(ext==".json"){rank=Regex.IsMatch(name,@"^(Map\d+|CommonEvents)\.json$",RegexOptions.IgnoreCase)?3:4;kind="JSON 字符串";}
     else if(ext==".txt"||ext==".tsv"){rank=5;kind="普通文本";}
     else if(Project.Sample(f,ref sampleBudget)){rank=3;kind="按内容匹配日文";}
     if(kind!=null)hits.Add(Tuple.Create(rank,f,kind));
    }
   }catch(UnauthorizedAccessException){skipped++;}catch(IOException){skipped++;}
  }
  foreach(var hit in hits.OrderBy(t=>t.Item1).ThenBy(t=>t.Item2,StringComparer.OrdinalIgnoreCase)){
   Paths.Add(hit.Item2);Labels.Add(hit.Item3+"    "+hit.Item2.Substring(root.Length).TrimStart('\\'));
  }
  if(probe&&Paths.Count>0){
   long budget=16*1024*1024;int found=0;var counts=new Dictionary<int,int>();
   var order=new List<Tuple<int,int>>();
   for(int i=0;i<Paths.Count;i++){
    int priority=1;
    if(Labels[i].StartsWith("SEC5 ")) {order.Add(Tuple.Create(-1,i));continue;}
    Project.CheckStop();
    if(Verified!=null&&Paths[i]==Verified.file){priority=0;counts[i]=Verified.rows.Count;}
    else if(i<120&&(Labels[i].StartsWith("按内容")||Labels[i].StartsWith("ScriptMagic ")||Labels[i].StartsWith("ISF ")||Labels[i].StartsWith("XP3 ")||Regex.IsMatch(Paths[i],@"\.(ks|txt|tsv|json)$",RegexOptions.IgnoreCase))){
     try{
      long size=new FileInfo(Paths[i]).Length;
      if(size<=budget&&size<=(Labels[i].StartsWith("ScriptMagic ")||Labels[i].StartsWith("ISF ")||Labels[i].StartsWith("XP3 ")?8388608:1048576)){
       budget-=size;var sample=new Project(Paths[i],cp,include);
       int n=sample.rows.Count;counts[i]=n;
       Labels[i]="匹配 "+n+" 条    "+Labels[i];
       priority=n>0?0:2;
       if(n>0&&!sample.binary&&Verified==null)Verified=sample;
      }
     }catch(IOException){priority=2;}catch(ArgumentException){priority=2;}catch(InvalidDataException){priority=2;}catch(UnauthorizedAccessException){priority=2;}catch(InvalidOperationException){priority=2;}
    }
    if(priority==0)found++;
    order.Add(Tuple.Create(priority,i));
   }
   if(limit||skipped>0)Verified=null;
   var indices=order.OrderBy(a=>a.Item1).ThenByDescending(a=>counts.ContainsKey(a.Item2)?counts[a.Item2]:0).Select(a=>a.Item2).ToArray();
   Paths=indices.Select(i=>Paths[i]).ToList();Labels=indices.Select(i=>Labels[i]).ToList();
   if(found!=1||order.Any(a=>a.Item1!=0))Verified=null;
  }else Verified=null;
  if(sampleBudget<=0)hints.Add("未知格式抽样已达 16 MiB 上限");
  Info="引擎线索 · "+(hints.Count==0?"未确定":string.Join(" / ",hints.Distinct()))+"    候选 "+Paths.Count+" 个"+(limit?"（已达扫描上限）":"")+(skipped>0?"    未读目录 "+skipped:"");
 }
}

static class Sas5Bridge{
 public static string ToolPath{
  get{
   string overridePath=Environment.GetEnvironmentVariable("GAMETEXTLAB_SAS5_TOOL");
   if(!string.IsNullOrEmpty(overridePath)&&File.Exists(overridePath))return overridePath;
   string root=AppDomain.CurrentDomain.BaseDirectory;
   foreach(string rel in new[]{@"SAS5Tool\SAS5文本工具.exe",@"SAS5文本工具\SAS5文本工具.exe"}){
    string path=Path.Combine(root,rel);if(File.Exists(path))return path;
   }
   return null;
  }
 }
 public static string Largest(IList<string> paths){
  if(paths==null||paths.Count==0)throw new InvalidOperationException("没有检测到 SEC5 文件。");
  string best=paths[0];long bestLength=-1;
  foreach(string path in paths){
   long length=0;try{length=new FileInfo(path).Length;}catch(IOException){}catch(UnauthorizedAccessException){}
   if(length>bestLength){best=path;bestLength=length;}
  }
  return Path.GetFullPath(best);
 }
 public static string SelectForExeDrop(string draggedPath,GameScan scan){
  if(scan==null||scan.Sec5Paths==null||scan.Sec5Paths.Count==0)return null;
  if(!Path.GetExtension(draggedPath).Equals(".exe",StringComparison.OrdinalIgnoreCase))return null;
  return Largest(scan.Sec5Paths);
 }
 public static string BuildArguments(string sec5,bool autoExtract){
  return (autoExtract?"--auto-extract ":"")+"\""+Path.GetFullPath(sec5)+"\"";
 }
 public static Process Launch(string sec5,bool autoExtract){
  string tool=ToolPath;
  if(tool==null)throw new FileNotFoundException("未找到随新版附带的 SAS5 文本工具。请保留与新版 EXE 同级的 SAS5Tool 文件夹。");
  var info=new ProcessStartInfo(tool,BuildArguments(sec5,autoExtract)){UseShellExecute=false,WorkingDirectory=Path.GetDirectoryName(tool)};
  return Process.Start(info);
 }
}

class Lab:Form{
 Project job;
 ComboBox mode=new ComboBox();CheckBox han=new CheckBox(),compact=new CheckBox();
 Label status=new Label(),title=new Label(),hint=new Label();
 DataGridView grid=new DataGridView();
 FlowLayoutPanel bar=new FlowLayoutPanel();
 Button diagnose,folder,scan,export,import,save,ai,stop,logs,fill;
 volatile bool cancel;bool busy;
 Button Btn(string label,Action act){
  Button b=new Button{Text=label,Width=92,Height=40,FlatStyle=FlatStyle.Flat,BackColor=Color.FromArgb(20,105,99),ForeColor=Color.White};
  b.FlatAppearance.BorderSize=0;b.Click+=(s,e)=>act();bar.Controls.Add(b);return b;
 }
 void Msg(string s){status.Text=s;}
 void Ready(bool v){
  jpLink.Enabled=txtConvert.Enabled=v;diagnose.Enabled=v&&job!=null;busy=!v;variants.Enabled=v&&!nativeMode.Checked;keepAll.Enabled=v;compact.Enabled=v&&gpu.Checked;folder.Enabled=gpu.Enabled=mode.Enabled=han.Enabled=scan.Enabled=v;
  bool engine=v&&job!=null&&job.xp&&!job.embedded;nativeMode.Enabled=engine;localize.Enabled=engine;
  bool has=v&&job!=null&&job.rows.Count>0;
  export.Enabled=has;import.Enabled=v;ai.Enabled=has&&!job.binary;logs.Enabled=v&&job!=null&&job.notes.Count>0;
  fill.Visible=true;fill.Enabled=has&&job.canFill;save.Text=has&&job.parallelText?"4 存逐行稿":has&&job.TxtOnly?"另存译文":has&&job.embedded?"4 存副本":has&&job.xp?"4 存 XP3":has&&job.binary?"4   等长副本":"4   生成副本";
  save.Enabled=has&&job.rows.Any(r=>r.cn!=null);
  stop.Enabled=false;
 }
 async void Work(Action action,Action done,bool canStop=false){
  Ready(false);cancel=false;stop.Enabled=canStop;
  try{await Task.Run(action);done();}
  catch(OperationCanceledException){Msg("扫描已停止");}
  catch(Exception ex){Msg("操作未完成 · "+ex.Message);MessageBox.Show(this,ex.Message,"请检查",MessageBoxButtons.OK,MessageBoxIcon.Warning);}
  finally{pulse.Stop();scanning=false;stop.Text="停止机翻";Ready(true);}
 }
 string Pick(bool write,string name,string filter){
  using(FileDialog dlg=write?(FileDialog)new SaveFileDialog():new OpenFileDialog()){
   dlg.Filter=filter;dlg.FileName=name;dlg.RestoreDirectory=true;
   if(write)((SaveFileDialog)dlg).OverwritePrompt=false;
   if(dlg.ShowDialog()!=DialogResult.OK)return null;
   if(write&&File.Exists(dlg.FileName)){MessageBox.Show("文件已存在。请另取一个新文件名，原文件不会被覆盖。");return null;}
   return dlg.FileName;
  }
 }
 void Scan(){
  string p=Pick(false,"","游戏文件|ISF;*.sec5;*.exe;*.dll;*.bin;*.dat;*.xp3;*.txt;*.ks;*.snr;*.tsv;*.json|所有文件|*.*");if(p==null)return;
  Analyze(p);
 }
 bool TryLaunchSas5(string sec5,bool autoExtract,int detected){
  string extra=detected>1?"（检测到 "+detected+" 个，默认打开最大的一个）":"";
  Msg("检测到 SAS5 / SEC5 文本 · 正在打开 SAS5 文本工具… "+Path.GetFileName(sec5)+extra);
  try{
   Sas5Bridge.Launch(sec5,autoExtract);
   Msg("已打开 SAS5 文本工具 · "+sec5+extra+"\n完成翻译后请回到 SAS5 工具内校验并回写。");
   return true;
  }catch(Exception ex){
   Msg("SAS5 文本工具启动失败 · "+ex.Message);
   MessageBox.Show(this,"检测到 SAS5 文本文件：\n"+sec5+"\n\n但无法启动随附的 SAS5 文本工具：\n"+ex.Message+"\n\n请确认新版 EXE 同级的 SAS5Tool 文件夹完整。","SAS5 文本工具",MessageBoxButtons.OK,MessageBoxIcon.Warning);
   return false;
  }
 }
 void Folder(){
  using(var dlg=new FolderBrowserDialog{Description="选择游戏主目录。只读查找脚本和资源，不启动游戏。",ShowNewFolderButton=false})
   if(dlg.ShowDialog()==DialogResult.OK)Discover(dlg.SelectedPath);
 }
 void Analyze(string path){
  if(File.Exists(path)&&Project.Sec(path)){
   TryLaunchSas5(Path.GetFullPath(path),true,1);return;
  }
  if(Project.LineSource(path)!=null){OpenFile(path);return;}
  try{if(Project.LooksLikeTranslation(path)){LoadTranslation(path);return;}}catch(IOException){}catch(UnauthorizedAccessException){}
  int cp=new[]{0,65001,932,1200,1201}[mode.SelectedIndex];bool include=han.Checked;
  FileSearch search=null;
  Msg(Path.GetExtension(path).Equals(".exe",StringComparison.OrdinalIgnoreCase)?"正在读取 EXE 内嵌包与外部资源…":"先分析 "+Path.GetFileName(path)+"，没有明确原文时将自动检索同目录和子目录…");
  ScanWork(Path.GetFileName(path),()=>search=new FileSearch(path,cp,include),()=>{
   if(search.Nearby!=null&&search.Nearby.Sec5Paths.Count>0&&Path.GetExtension(path).Equals(".exe",StringComparison.OrdinalIgnoreCase)){
    string sec5=Sas5Bridge.SelectForExeDrop(path,search.Nearby);
    if(sec5!=null&&TryLaunchSas5(sec5,true,search.Nearby.Sec5Paths.Count))return;
   }
   if(search.Nearby==null||search.Nearby.Verified!=null){
    grid.RowCount=0;job=search.Direct;Present();
    if(search.Nearby!=null)Msg("找到文本资源 · "+job.file+"\n"+job.Advice);
    return;
   }
   ShowCandidates(Path.GetDirectoryName(path),search.Nearby,search.Direct!=null||Path.GetExtension(path).Equals(".exe",StringComparison.OrdinalIgnoreCase)?path:null,Path.GetFileName(path)+" · "+search.Reason);
  });
 }
 void Discover(string root){
  if(Project.LineSource(root)!=null){OpenFile(root);return;}
  int cp=new[]{0,65001,932,1200,1201}[mode.SelectedIndex];bool include=han.Checked;
  GameScan result=null;Msg("正在查找脚本和引擎线索…");
  ScanWork(root,()=>result=new GameScan(root,true,cp,include),()=>{
   if(result.Verified!=null){grid.RowCount=0;job=result.Verified;Present();Msg("找到文本资源 · "+job.file+"\n"+job.Advice);return;}
   ShowCandidates(root,result,null,null);
  });
 }
 void ShowCandidates(string root,GameScan result,string exe,string reason){
   if(reason!=null)result.Info=reason+"\n"+result.Info;
   Msg(result.Info);
   using(var dlg=new Form{Text="识别游戏 · "+root,ClientSize=new Size(790,456),StartPosition=FormStartPosition.CenterParent,Font=Font}){
    var info=new Label{Text=result.Info+"\n"+(result.Paths.Count==0?"没有找到支持的脚本。专用资源包需要独立适配。":"请选择一项进行解析。引擎线索不代表支持该游戏的内嵌汉化。")+"\n已检索子目录。普通文本可能是配置或说明，请核对预览。",AutoEllipsis=true};
    info.SetBounds(15,10,760,78);
    var list=new ListBox{HorizontalScrollbar=true};list.SetBounds(15,90,760,300);list.Items.AddRange(result.Labels.ToArray());
    if(list.Items.Count>0)list.SelectedIndex=0;
    var open=new Button{Text="扫描所选资源",Enabled=list.Items.Count>0,DialogResult=DialogResult.OK};open.SetBounds(15,401,160,38);
    var raw=new Button{Text="查看原文件二进制候选",Visible=exe!=null,DialogResult=DialogResult.Retry};raw.SetBounds(195,401,190,38);
    var close=new Button{Text="取消",DialogResult=DialogResult.Cancel};close.SetBounds(660,401,115,38);
    dlg.Controls.AddRange(new Control[]{info,list,open,raw,close});dlg.CancelButton=close;
    list.DoubleClick+=(sender,args)=>{if(list.SelectedIndex>=0)dlg.DialogResult=DialogResult.OK;};
    var answer=dlg.ShowDialog(this);
    string chosen=answer==DialogResult.OK&&list.SelectedIndex>=0?result.Paths[list.SelectedIndex]:answer==DialogResult.Retry?exe:null;
    if(chosen!=null)BeginInvoke(new Action(()=>OpenFile(chosen)));
    else if(job!=null)Msg("仍显示上次结果 · "+job.Advice);
   }
 }
 void OpenFile(string p){
  int cp=new[]{0,65001,932,1200,1201}[mode.SelectedIndex];bool inc=han.Checked;
  job=null;grid.RowCount=0;title.Text=Path.GetFileName(p);Msg("正在读取文件和定位文本…");
  Project candidate=null;ScanWork(p,()=>candidate=new Project(p,cp,inc),()=>{job=candidate;Present();});
 }
 void Present(){
   Page(0);
   bool canEngine=job.xp&&!job.embedded;
   if(nativeMode.Checked&&!canEngine)nativeMode.Checked=false;
   title.Text=job.Profile+"    /    "+job.rows.Count+(job.xp?" 个片段":" 条")+"    /    "+Path.GetFileName(job.file);
   Msg(job.Advice+"   跳过 "+job.notes.Count+" 项"+(job.xp?"   防乱码替换："+(variants.Checked?"开":"关")+(nativeMode.Checked?"   原生中文：开":""):""));
 }
 void Export(){
  string p=Pick(true,Path.GetFileName(job.file)+(job.isf?".英文.txt":".日文.txt"),"UTF-8 文本|*.txt");if(p==null)return;
  Work(()=>job.Export(p),()=>Msg("已导出  "+p));
 }
  Button txtConvert,localize;
 void ConvertFile(){
  string path=Pick(false,"","TXT 文本|*.txt|所有文件|*.*");if(path==null)return;
  using(var dlg=new Form{Text="TXT 相似字替换",Font=Font,ClientSize=new Size(530,276),StartPosition=FormStartPosition.CenterParent,MaximizeBox=false,FormBorderStyle=FormBorderStyle.FixedDialog}){
   var name=new Label{Text=Path.GetFileName(path),AutoEllipsis=true};name.SetBounds(20,15,490,26);
   var a=new Label{Text="原 TXT 编码"};a.SetBounds(20,57,150,29);
   var b=new Label{Text="目标字符集"};b.SetBounds(20,100,150,29);
   var src=new ComboBox{DropDownStyle=ComboBoxStyle.DropDownList};src.SetBounds(178,53,325,30);
   src.Items.AddRange(new[]{"UTF-8（带 BOM 自动识别）","简体中文 GBK","日文 Shift-JIS","UTF-16 LE","UTF-16 BE"});src.SelectedIndex=path.EndsWith(".JIS.txt",StringComparison.OrdinalIgnoreCase)?2:0;
   var dst=new ComboBox{DropDownStyle=ComboBoxStyle.DropDownList};dst.SetBounds(178,96,325,30);
   dst.Items.AddRange(new[]{"日文 Shift-JIS（CP932）","简体中文 GBK（CP936）"});dst.SelectedIndex=0;
   var native=new CheckBox{Checked=true,Enabled=false,Text="按目标编码保存（Shift-JIS 强制开启）"};dst.SelectedIndexChanged+=(s,e)=>{native.Enabled=dst.SelectedIndex!=0;if(!native.Enabled)native.Checked=true;};native.SetBounds(20,137,490,30);
   var note=new Label{Text="Shift-JIS 优先使用相似字，再用拼音，未知符号写为 U+码位。保留 .JIS.txt 后缀可直接导入工坊。"};note.SetBounds(20,171,490,48);
   var ok=new Button{Text="选择另存位置",DialogResult=DialogResult.OK};ok.SetBounds(243,227,144,35);
   var close=new Button{Text="取消",DialogResult=DialogResult.Cancel};close.SetBounds(400,227,103,35);
   dlg.Controls.AddRange(new Control[]{name,a,b,src,dst,native,note,ok,close});dlg.CancelButton=close;
   if(dlg.ShowDialog(this)!=DialogResult.OK)return;
   int from=new[]{65001,936,932,1200,1201}[src.SelectedIndex],to=dst.SelectedIndex==0?932:936;
   bool direct=native.Checked;
   string dest=Pick(true,Path.GetFileNameWithoutExtension(path)+(to==932?".JIS.txt":".换字.txt"),"TXT 文本|*.txt");if(dest==null)return;
   string info=null;Msg("正在逐行检查和替换…");
   Work(()=>info=Project.ConvertTxt(path,dest,from,to,direct),()=>{
    Msg(info+"  "+dest);
    MessageBox.Show(this,info+"\n\n"+dest+"\n清单："+dest+".review.tsv","TXT 换字完成");
   });
  }
 }

 void ReviewVariants(){
  if(job.Replacements.Count==0)return;
  using(var dlg=new Form{Text="替换预览 · 原 TXT 未修改 · "+job.Unresolved+" 条待处理",Width=760,Height=470,StartPosition=FormStartPosition.CenterParent,Font=Font}){
   var box=new TextBox{Dock=DockStyle.Fill,Multiline=true,ReadOnly=true,ScrollBars=ScrollBars.Vertical,MaxLength=0};
   box.Text="请核对字义。待处理的字保留原样，需修改原译文后重新导入。可按 Ctrl+A、Ctrl+C 复制清单。\r\n"+string.Join("\r\n",job.Replacements);
   dlg.Controls.Add(box);dlg.ShowDialog(this);
  }
 }
 void Import(){
  string path=Pick(false,"","带编号译文|*.txt|所有文件|*.*");if(path!=null)LoadTranslation(path);
 }
 void LoadTranslation(string path){
  if(job!=null&&job.parallelText){ScanWork("核对逐行译文",()=>job.Import(path),()=>{Present();Msg(job.ImportInfo);});return;}
  bool uni=nativeMode.Checked,adapt=!uni&&variants.Checked;Project data=null;
  ScanWork("核对译文编号与原包",()=>data=Project.OpenTranslation(path,job,adapt,uni),()=>{
   grid.RowCount=0;job=data;Present();Msg(Path.GetFileName(job.file)+" · "+job.ImportInfo+(uni?" 原生中文：已保留完整 Unicode，请点击「引擎中文化」生成补丁。":adapt?" 可点击防乱码检查查看换字明细。":" 防乱码替换已关闭。"));
  });
 }
 void FillGame(){
  string txt=null;
  if(!job.rows.Any(r=>r.cn!=null)){
   txt=Pick(false,"","选择已翻译的带编号 TXT|*.txt");if(txt==null)return;
  }
  string parent;
  using(var dlg=new FolderBrowserDialog{Description="选择输出位置。程序会新建独立文件夹，保留原游戏与存档。",SelectedPath=AppDomain.CurrentDomain.BaseDirectory}){
   if(dlg.ShowDialog()!=DialogResult.OK)return;parent=dlg.SelectedPath;
  }
  if(MessageBox.Show(job.rk?"仅在独立副本中调整 Game.exe 字体和字符集，脚本统一为 GBK，校正半角符号。超长或无法编码时停止。不会修改原游戏，继续吗？":"将回填剧情并调整新副本 Koneko_US.exe 的语言、代码页和字体。只支持已验证的美版，不复制存档，不修改原游戏或系统设置。继续吗？","内嵌中文副本",MessageBoxButtons.YesNo,MessageBoxIcon.Question)!=DialogResult.Yes)return;
  Msg("正在写入中文并核对每一处改动…");
  bool adapt=variants.Checked;
  if(txt!=null&&adapt){Work(()=>job.Import(txt,true),()=>{grid.Invalidate();ReviewVariants();Msg("已载入，请核对替换预览后再次点击中文回填。");});return;}
  Work(()=>{if(txt!=null)job.Import(txt);job.MakeCopy(parent);},()=>{
   grid.Invalidate();
   string summary="已回填 "+job.Filled+" 条（含修正 "+job.Adjusted+" 条），保留 "+job.Kept+" 条原文。";
   Msg(summary+"   "+job.LastCopy);
   if(MessageBox.Show(summary+"\n"+job.LastCopy+(job.rk?"\n请直接运行副本 Game.exe，不要使用日文转区。详见 script.dat.report.tsv。打开副本文件夹？":"\n请运行副本中的 Koneko_US.exe。详见 ISF.report.tsv。打开副本文件夹？"),"中文回填完成",MessageBoxButtons.YesNo)==DialogResult.Yes)
   Process.Start("explorer.exe","\""+job.LastCopy+"\"");
  });
 }
 void LocalizeEngine(){
  if(job==null||!job.xp||job.embedded)return;
  if(!nativeMode.Checked||!job.Native){MessageBox.Show(this,"请先勾选顶部「原生中文」，再重新导入译文或重新本地机翻一次，以保留完整 Unicode 汉字；然后再点击「引擎中文化」。","引擎中文化",MessageBoxButtons.OK,MessageBoxIcon.Information);return;}
  if(!job.rows.Any(r=>r.cn!=null)){MessageBox.Show(this,"还没有导入译文。请先导入带编号的译文，再生成引擎中文化补丁。","引擎中文化",MessageBoxButtons.OK,MessageBoxIcon.Information);return;}
  string folder=Path.GetDirectoryName(job.file);
  var candidates=Project.EngineExeCandidates(folder);
  string exe=null;
  if(candidates.Count==1)exe=candidates[0];
  else if(candidates.Count==0){MessageBox.Show(this,"在游戏目录中没有找到带可识别 TJS 字体字符集模式的主程序。\n\n本转换只支持已匹配的 PuppetEngine / KiriKiri2 版本；已汉化或不同版本的 EXE 需要手动适配。","引擎中文化",MessageBoxButtons.OK,MessageBoxIcon.Warning);return;}
  else{
   using(var dlg=new OpenFileDialog{Title="选择游戏主程序",Filter="游戏主程序|*.exe|所有文件|*.*",InitialDirectory=folder,CheckFileExists=true}){
    if(dlg.ShowDialog(this)!=DialogResult.OK)return;exe=dlg.FileName;
   }
  }
  if(exe==null)return;
  string dataName=Path.GetFileName(job.file);
  if(MessageBox.Show(this,"将为 "+Path.GetFileName(exe)+" 生成引擎中文化补丁。\n\n- 读取 "+dataName+" 与 core.xp3 中的全部脚本和配置文本\n- 应用当前译文并转为 UTF-16LE + BOM\n- 字体改为 SimHei，EXE 字符集改为 GB2312\n- 输出 additional.xp3 与中文版 EXE\n\n仅适用于能读取 UTF-16LE BOM 脚本并会自动加载 additional.xp3 的 PuppetEngine / KiriKiri2 引擎。不会覆盖原游戏文件。\n\n继续选择输出位置吗？","引擎中文化",MessageBoxButtons.YesNo,MessageBoxIcon.Question)!=DialogResult.Yes)return;
  string stem=Path.GetFileNameWithoutExtension(exe);
  if(stem.EndsWith("_chs",StringComparison.OrdinalIgnoreCase))stem=stem.Substring(0,stem.Length-4);
  string chs=stem+"_chs.exe";
  string outDir=null;
   while(outDir==null){
    string parent;
    using(var dlg=new FolderBrowserDialog{Description="选择输出位置。程序会新建独立的引擎中文化文件夹，不会修改原游戏。建议选择游戏目录或 D: 盘等可写位置；若所选位置不可写，程序会自动改用游戏目录或程序目录。",ShowNewFolderButton=true,SelectedPath=folder}){
     if(dlg.ShowDialog(this)!=DialogResult.OK)return;parent=dlg.SelectedPath;
    }
    string createError;
    if(TryCreateEngineOutput(parent,stem,out outDir,out createError))break;
    string failed=outDir;
    var fallbackList=new List<string>();
    var seen=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
    if(!string.IsNullOrEmpty(parent))seen.Add(parent.TrimEnd(Path.DirectorySeparatorChar,Path.AltDirectorySeparatorChar));
    string appDir=null,localBase=null,tempBase=null;
    try{appDir=Path.GetDirectoryName(Application.ExecutablePath);}catch{}
    try{localBase=Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);}catch{}
    try{tempBase=Path.GetTempPath();}catch{}
    string[] fallbackParents=new string[]{folder,string.IsNullOrEmpty(exe)?null:Path.GetDirectoryName(exe),appDir,string.IsNullOrEmpty(localBase)?null:Path.Combine(localBase,"GameTextLab"),string.IsNullOrEmpty(tempBase)?null:Path.Combine(tempBase,"GameTextLab")};
    foreach(string candidateParent in fallbackParents){
     if(string.IsNullOrEmpty(candidateParent))continue;
     string normalized=candidateParent.TrimEnd(Path.DirectorySeparatorChar,Path.AltDirectorySeparatorChar);
     if(seen.Add(normalized))fallbackList.Add(candidateParent);
    }
    string autoDir=null,autoError=null;int usedIndex=-1;
    if(fallbackList.Count>0&&TryCreateEngineOutputFallback(fallbackList.ToArray(),stem,out autoDir,out autoError,out usedIndex)){
     outDir=autoDir;
     MessageBox.Show(this,"所选位置无法创建输出文件夹。\n\n位置："+failed+"\n原因："+createError+"\n\n可能原因：\n- Windows 安全中心的“受控文件夹访问”或杀毒软件拦截\n- 当前用户没有桌面、文档等受保护位置的写权限\n- 磁盘只读或空间不足\n\n已自动改用可写位置并继续生成：\n"+outDir+"\n\n如需输出到桌面，可在安全软件中允许 GameTextLab.exe。","已自动更换输出位置",MessageBoxButtons.OK,MessageBoxIcon.Information);
     break;
    }
    var answer=MessageBox.Show(this,"无法在所选位置及备用位置创建输出文件夹。\n\n"+failed+"\n\n"+createError+"\n\n可能原因：\n- Windows 安全中心的“受控文件夹访问”或杀毒软件拦截\n- 当前用户没有桌面、文档等受保护位置的写权限\n- 磁盘只读或空间不足\n\n请改选游戏目录、D: 盘等可写位置，或在安全软件中允许 GameTextLab.exe。\n\n是否重新选择输出位置？","无法创建输出文件夹",MessageBoxButtons.YesNo,MessageBoxIcon.Warning);
    if(answer!=DialogResult.Yes)return;
    outDir=null;
  }
  Msg("正在重编码脚本、生成 additional.xp3 并修补字体字符集…");
  Work(()=>job.BuildEngineChinese(outDir,exe),()=>{
   Msg("已生成引擎中文化补丁 · "+outDir);
   if(MessageBox.Show(this,"已生成引擎中文化补丁。\n\n输出："+outDir+"\n\n请将 additional.xp3 和 "+chs+" 复制到原游戏目录（若已有 additional.xp3 请先备份），然后运行 "+chs+"。\n\n详细说明见输出文件夹中的「引擎中文化说明.txt」。\n\n打开输出文件夹？","引擎中文化完成",MessageBoxButtons.YesNo,MessageBoxIcon.Information)==DialogResult.Yes)
    try{Process.Start("explorer.exe","\""+outDir+"\"");}catch(Exception ex){Msg("已生成，但打开输出文件夹失败 · "+ex.Message);}
  });
 }
 internal static bool TryCreateEngineOutput(string parent,string stem,out string outputDir,out string error){
  outputDir=null;error=null;
  try{
   string root=Path.Combine(parent,"引擎中文化_"+stem),candidate=root;
   for(int i=2;Directory.Exists(candidate)||File.Exists(candidate);i++)candidate=root+"_"+i;
   outputDir=candidate;
   Directory.CreateDirectory(candidate);
   return true;
  }catch(Exception ex){
   if(!(ex is UnauthorizedAccessException||ex is IOException||ex is ArgumentException||ex is NotSupportedException||ex is System.Security.SecurityException))throw;
   error=ex.Message;
   return false;
  }
 }
 internal static bool TryCreateEngineOutputFallback(string[] parents,string stem,out string outputDir,out string error,out int usedIndex){
  outputDir=null;error=null;usedIndex=-1;
  for(int i=0;i<parents.Length;i++){
   string dir,err;
   if(TryCreateEngineOutput(parents[i],stem,out dir,out err)){outputDir=dir;error=null;usedIndex=i;return true;}
   error=err;
  }
  return false;
 }
 void Save(){
  if(job.Native){MessageBox.Show("当前译文按「原生中文」载入，保留完整 Unicode 汉字，不能按原来的 CP932 编码保存 XP3。\n\n请点击顶部「引擎中文化」，生成 additional.xp3 和带字体字符集补丁的中文版 EXE。","原生中文",MessageBoxButtons.OK,MessageBoxIcon.Information);return;}
  if(job.parallelText){
   var target=Pick(true,"zh.lines.中文.txt","UTF-8 逐行译文|*.txt");if(target==null)return;
   Work(()=>job.SaveLines(target),()=>Msg("已另存逐行译稿 "+target));return;
  }
  if(job.TxtOnly){
   var txt=Pick(true,Path.GetFileName(job.file)+".校对.txt","译文 TXT|*.txt");if(txt==null)return;
   Work(()=>{using(var w=new StreamWriter(new FileStream(txt,FileMode.CreateNew),new UTF8Encoding(true)))
    foreach(var r in job.rows)w.WriteLine(r.id+"\t"+Project.Flat(r.cn??r.src));},()=>Msg("已保存文本，未改动游戏  "+txt));return;
  }
  if(job.binary&&MessageBox.Show("只生成等长副本。即使长度相同也可能损坏程序、导致签名失效或乱码。仅用于你有权修改的离线文件，确认已核对每一条吗？","二进制写回",MessageBoxButtons.YesNo,MessageBoxIcon.Warning)!=DialogResult.Yes)return;
  string p;
  if(job.embedded){
   using(var dlg=new FolderBrowserDialog{Description="选择保存位置，将新建子目录，按原名保存 EXE 和连续补丁。",SelectedPath=Path.GetDirectoryName(job.file)}){
    if(dlg.ShowDialog()!=DialogResult.OK)return;
    var root=Path.Combine(dlg.SelectedPath,Path.GetFileNameWithoutExtension(job.file)+"_CN");
    p=root;for(int i=2;Directory.Exists(p)||File.Exists(p);i++)p=root+"_"+i;
   }
  }else{
   p=Pick(true,Path.GetFileNameWithoutExtension(job.file)+".中文"+Path.GetExtension(job.file),job.xp?"完整 XP3|*.xp3":"新文件|*.*");if(p==null)return;
   if(job.xp&&!p.EndsWith(".xp3",StringComparison.OrdinalIgnoreCase)){MessageBox.Show("请使用 .xp3 扩展名");return;}
  }
  Work(()=>job.Save(p),()=>{Msg("已写入并读回校验  "+p);MessageBox.Show("已生成 "+p+"\n"+(job.embedded?"请将输出的 EXE 和 XP3 一起放进完整的游戏副本，保留 DLL 等其他文件。修改可能使签名失效。":"请在游戏副本中测试。"));});
 }
 void AI(){
  if(job.binary){MessageBox.Show("二进制候选可能包含程序常量，请先导出、手选并翻译确认过的条目。");return;}
  string p=Pick(true,Path.GetFileName(job.file)+(gpu.Checked?".GPU机翻.txt":".CPU机翻.txt"),"译文 TXT|*.txt");if(p==null)return;
  written=0;skip=0;
  bool uni=job.xp&&nativeMode.Checked;
  bool adapt=!job.parallelText&&!uni&&variants.Checked,full=keepAll.Checked,useGPU=gpu.Checked,low=useGPU&&compact.Checked; Msg(useGPU?"正在加载混元 · Vulkan0 显卡加速…":"正在加载混元 · CPU…");
  Work(()=>{Translate(p,null,useGPU,low,full,adapt,uni);if((job.parallelText||job.TxtOnly||adapt||uni)&&written>0)job.Import(p,adapt,uni);},()=>{
   grid.Invalidate();if(adapt&&written>0)ReviewVariants();
   string tail=uni&&written>0?"已按原生中文载入，可点击「引擎中文化」生成汉化补丁。":adapt&&written>0?"已载入替换预览，请核对。":job.canFill&&written>0?"已载入，可直接中文回填。":(job.parallelText||job.TxtOnly)&&written>0?"已载入，可另存译文。":"请用「导入译文」核对 "+p;
   Msg((cancel?"已停止":"机翻结束")+" · 写入 "+written+(full?"，保留原文 "+skip+"。待核对清单："+p+".review.tsv  ":"，跳过 "+skip+"。")+tail);
  },true);
 }
 int written,skip;
 CheckBox gpu=new CheckBox(),keepAll=new CheckBox(),variants=new CheckBox(),nativeMode=new CheckBox();
 ToolTip tips=new ToolTip();
 public string BackendInfo="";
 public double Seconds;
 internal static string Problem(Row row,string v,bool unicode=false){
  if(string.IsNullOrWhiteSpace(v))return "未返回完整译文";
  if(v==row.src)return "与原文相同";
  if(v.Contains("\0")||Regex.IsMatch(v,@"^\s*[;@*]|[\[\]]")||Project.Marks(v)!=Project.Marks(row.src))return "标记或控制符异常";
  if(!unicode){
   try{if(row.enc.GetString(row.enc.GetBytes(v))!=v)return "编码无法往返";}
   catch(EncoderFallbackException){return "原编码不支持";}
  }
  return null;
 }
 internal static async Task<string> Retry(Row row,Func<string,Task<string>> ask,Func<bool> stopped,bool adapt=false,bool unicode=false){
  string v="";
  for(int attempt=0;attempt<3&&!stopped();attempt++){
   try{
    var output=new StringBuilder();
    for(int i=0;i<row.src.Length;){
     int n=Math.Min(1600,row.src.Length-i);
     if(i+n<row.src.Length){
      int end=row.src.LastIndexOfAny(new[]{'。','！','？','\n','、','，',' '},i+n-1,n/2);
      if(end>=i)n=end-i+1;
      if(char.IsHighSurrogate(row.src[i+n-1]))n--;
     }
     if(stopped())return "";
     var part=await ask(row.src.Substring(i,n)).ConfigureAwait(false);
     if(string.IsNullOrWhiteSpace(part)){output.Clear();break;}
     output.Append(part);i+=n;
    }
    v=output.ToString();
    var issue=Problem(row,v,unicode);if(issue==null||(!unicode&&adapt&&(issue=="原编码不支持"||issue=="编码无法往返"))||Regex.IsMatch(row.src,@"^[\p{P}\p{S}\s\d]+$"))break;
   }catch(Exception ex){
    if(!(ex is System.Net.Http.HttpRequestException||ex is OperationCanceledException||ex is InvalidOperationException||ex is ArgumentException||ex is KeyNotFoundException||ex is InvalidCastException||ex is IndexOutOfRangeException))throw;
    v="";
   }
  }
  return v;
 }
 static async Task<string> Request(System.Net.Http.HttpClient http,string src){
  var js=new JavaScriptSerializer();
  var body=js.Serialize(new{messages=new[]{new{role="user",content="将以下文本翻译为中文，注意只需要输出翻译后的结果，不要额外解释，保留所有变量和控制符：\n"+src}},temperature=0.3,max_tokens=3072,stream=false});
  using(var content=new System.Net.Http.StringContent(body,Encoding.UTF8,"application/json"))
  using(var res=await http.PostAsync("v1/chat/completions",content).ConfigureAwait(false)){
   res.EnsureSuccessStatusCode();
   var obj=js.Deserialize<Dictionary<string,object>>(await res.Content.ReadAsStringAsync().ConfigureAwait(false));
   var choice=(Dictionary<string,object>)((System.Collections.ArrayList)obj["choices"])[0];
   return Convert.ToString(choice["finish_reason"])=="stop"?Convert.ToString(((Dictionary<string,object>)choice["message"])["content"]).Trim():"";
  }
 }
 public void Translate(string p,Project test=null,bool useGPU=true,bool low=false,bool full=false,bool adapt=false,bool unicode=false){
  if(test!=null)job=test;
  written=skip=0;
  string root=AppDomain.CurrentDomain.BaseDirectory,runtimeFolder=useGPU?"vulkan":"runtime";
  string model=Path.Combine(root,"Hy-MT3-1.8B-Q4_K_M.gguf"),exe=Path.Combine(root,runtimeFolder,"llama-server.exe");
  if(!File.Exists(model)||!File.Exists(exe)){
   string parent=Path.GetFullPath(Path.Combine(root,".."));
   string parentModel=Path.Combine(parent,"Hy-MT3-1.8B-Q4_K_M.gguf"),parentExe=Path.Combine(parent,runtimeFolder,"llama-server.exe");
   if(File.Exists(parentModel)&&File.Exists(parentExe)){root=parent;model=parentModel;exe=parentExe;}
  }
  if(!File.Exists(model)||!File.Exists(exe))throw new Exception("找不到模型或运行组件："+exe+"。请保持模型和 runtime/vulkan 位于主程序同目录或上级目录。");
  var listener=new System.Net.Sockets.TcpListener(System.Net.IPAddress.Loopback,0);listener.Start();
  int port=((System.Net.IPEndPoint)listener.LocalEndpoint).Port;listener.Stop();
  string token=Guid.NewGuid().ToString("N");
  int slots=useGPU&&!low?4:1;
  string settings=useGPU?" -lv 4 -ngl 99 --device Vulkan0 -c "+(8192*slots)+" -np "+slots:" -ngl 0 -c 8192 -np 1";
  var psi=new ProcessStartInfo(exe,"-m \""+model+"\" --host 127.0.0.1 --port "+port+" --api-key "+token+settings+" --jinja"){UseShellExecute=false,CreateNoWindow=true,RedirectStandardError=true,WorkingDirectory=Path.GetDirectoryName(exe)};
  var info=new StringBuilder();
  using(var http=new System.Net.Http.HttpClient(new System.Net.Http.HttpClientHandler{UseProxy=false,AllowAutoRedirect=false,MaxConnectionsPerServer=slots*2}))
  using(var server=new Process{StartInfo=psi}){
   http.Timeout=TimeSpan.FromMinutes(10);
   server.ErrorDataReceived+=(sender,e)=>{
    if(e.Data!=null&&Regex.IsMatch(e.Data,@"offloaded \d+|Vulkan0.*(RTX|model buffer)|n_ctx_per_seq|n_seq_max|n_slots =|offload"))lock(info){if(info.Length<3000)info.AppendLine(e.Data);}
   };
   server.Start();
   try{
    server.BeginErrorReadLine();
    http.BaseAddress=new Uri("http://127.0.0.1:"+port+"/");http.DefaultRequestHeaders.Authorization=new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer",token);
    for(int i=0;!cancel;i++){
     if(server.HasExited||i>=240)throw new Exception(useGPU?"GPU 加载失败。请释放显存或取消勾选 GPU 加速后再试。":"CPU 加载失败，请检查内存与模型路径。");
     try{using(var res=http.GetAsync("health").GetAwaiter().GetResult())if(res.IsSuccessStatusCode)break;}catch(System.Net.Http.HttpRequestException){}
     System.Threading.Thread.Sleep(250);
    }
    if(cancel)return;
    lock(info)BackendInfo=info.ToString();
    if(useGPU&&!Regex.IsMatch(BackendInfo,@"offloaded [1-9]\d*/|Vulkan0.*model buffer size\s*=\s*[1-9]"))throw new Exception("无法确认模型已载入显存。请检查 Vulkan 组件或切换到 CPU。");
    string label=useGPU?"GPU · Vulkan0 × "+slots:"CPU"; if(test==null)BeginInvoke(new Action(()=>Msg(label+"   模型已加载，首批翻译可能需要数十秒…")));
    var timer=Stopwatch.StartNew();
    var cache=new Dictionary<string,Task<string>>();
    var queue=new Queue<KeyValuePair<Row,Task<string>>>();
    int next=0;
    using(var review=full?new StreamWriter(new FileStream(p+".review.tsv",FileMode.CreateNew),new UTF8Encoding(true)):null)
    using(var w=new StreamWriter(new FileStream(p,FileMode.CreateNew),new UTF8Encoding(true))){
     w.AutoFlush=true;
     if(full){review.AutoFlush=true;review.WriteLine("编号\t原因\t原文");}
     while(next<job.rows.Count||queue.Count>0){
      while(!cancel&&next<job.rows.Count&&queue.Count<slots*2){
       var row=job.rows[next++];Task<string> result;
       if(row.cn!=null)result=Task.FromResult(row.cn);
       else if(!full&&row.src.Length>1800)result=Task.FromResult("");
        else if(!cache.TryGetValue(row.src,out result))cache[row.src]=result=full?Retry(row,x=>Request(http,x),()=>cancel,adapt,unicode):Request(http,row.src);
       queue.Enqueue(new KeyValuePair<Row,Task<string>>(row,result));
      }
      if(queue.Count==0){
       if(full&&cancel)while(next<job.rows.Count){
        var pending=job.rows[next++];
        w.WriteLine(pending.id+"\t"+Project.Flat(pending.cn??pending.src));
        if(pending.cn!=null)written++;
        else{skip++;review.WriteLine(pending.id+"\t已停止，未处理\t"+Project.Flat(pending.src));}
       }
       break;
      }
      var pair=queue.Dequeue();var r=pair.Key;var v=pair.Value.GetAwaiter().GetResult();
       string issue=full&&r.cn!=null?null:Problem(r,v,unicode);
       if(adapt&&!unicode&&(issue=="原编码不支持"||issue=="编码无法往返"))issue=null;
      if(issue==null){w.WriteLine(r.id+"\t"+Project.Flat(v));written++;}
      else{
       skip++;
       if(full){w.WriteLine(r.id+"\t"+Project.Flat(r.src));review.WriteLine(r.id+"\t"+issue+"\t"+Project.Flat(r.src));}
      }
      int n=written+skip;
      if(test==null&&!cancel&&(n%10==0||n<=10||n==job.rows.Count)){
       var msg=label+"   "+n+" / "+job.rows.Count+"    "+(n/Math.Max(.01,timer.Elapsed.TotalSeconds)).ToString("F1")+" 条/秒   已写入 "+written+(full?"   待核对 ":"   跳过 ")+skip;
       BeginInvoke(new Action(()=>Msg(msg)));
      }
     }
    }
    Seconds=timer.Elapsed.TotalSeconds;
   }finally{if(!server.HasExited)server.Kill();server.WaitForExit();lock(info)BackendInfo=info.ToString();}
  }
 }

 void FromPath(string input){
  string path=(input??"").Trim().Trim('"');
  if(Directory.Exists(path))Discover(Path.GetFullPath(path));
  else if(File.Exists(path)){
   path=Path.GetFullPath(path);
   Analyze(path);
  }else Msg("未找到路径。请复制一个游戏目录或文件的完整路径。");
 }
 const int PageSize=200;
 int page;bool scanning;string scanLabel;DateTime started;
 Timer pulse=new Timer();
 void Page(int index){
  if(job==null||index<0||index>Math.Max(0,(job.rows.Count-1)/PageSize))return;
  grid.RowCount=0;page=index;
  grid.RowCount=Math.Min(PageSize,job.rows.Count-page*PageSize);
  hint.Text=job.rows.Count==0?"":(page+1)+" / "+((job.rows.Count+PageSize-1)/PageSize);
  grid.Invalidate();
 }
 bool pendingDrop;
 void AcceptFiles(Control c){
  c.AllowDrop=true;
  c.DragEnter+=DropCheck;
  c.DragOver+=DropCheck;
  c.DragDrop+=ReceiveFiles;
 }
 void DropCheck(object sender,DragEventArgs e){
  e.Effect=DragDropEffects.None;
  if(busy||pendingDrop||e.Data==null)return;
  if((e.AllowedEffect&DragDropEffects.Copy)!=0&&e.Data.GetDataPresent(DataFormats.FileDrop,false))
   e.Effect=DragDropEffects.Copy;
 }
 void ReceiveFiles(object sender,DragEventArgs e){
  DropCheck(sender,e);
  if(e.Effect==DragDropEffects.None)return;
  try{
   var files=e.Data.GetData(DataFormats.FileDrop,false) as string[];
   if(files==null||files.Length==0){Msg("未收到本地路径，请复制路径后按 Ctrl+V。");return;}
   string path=files[0];
   pendingDrop=true;
   BeginInvoke(new Action(()=>{pendingDrop=false;if(!busy)FromPath(path);}));
  }catch(System.Runtime.InteropServices.ExternalException){pendingDrop=false;Msg("无法读取拖入的文件，请复制路径后按 Ctrl+V。");}
 }
 void ScanWork(string label,Action act,Action finish){
  scanning=true;scanLabel=label;started=DateTime.UtcNow;pulse.Start();stop.Text="停止扫描";
  Work(()=>{try{Project.StopRequested=()=>cancel;act();Project.CheckStop();}finally{Project.StopRequested=null;}},()=>{pulse.Stop();finish();},true);
 }
 Button jpLink;
 public static string MakeJapaneseLink(string game){
  game=Path.GetFullPath(game);
  if(!File.Exists(game)||!game.EndsWith(".exe",StringComparison.OrdinalIgnoreCase))throw new IOException("请选择游戏 EXE。");
  using(var reader=new BinaryReader(File.OpenRead(game))){
   if(reader.BaseStream.Length<64||reader.ReadUInt16()!=0x5a4d)throw new InvalidDataException("无效的 Windows 程序。");
   reader.BaseStream.Position=60;long pe=reader.ReadUInt32();
   if(pe>reader.BaseStream.Length-26)throw new InvalidDataException("程序头不完整。");
   reader.BaseStream.Position=pe;
   if(reader.ReadUInt32()!=0x4550||reader.ReadUInt16()!=0x14c)throw new InvalidDataException("此转区组件仅适用于 x86 游戏，未生成快捷方式。");
  }
  var folder=Path.GetDirectoryName(game);
  string le=Path.Combine(AppDomain.CurrentDomain.BaseDirectory,"LocaleEmulator");
  foreach(var f in new[]{"LEProc.exe","LEConfig.xml","LECommonLibrary.dll","LoaderDll.dll","LocaleEmulator.dll"})
   if(!File.Exists(Path.Combine(le,f)))throw new FileNotFoundException("请保留工坊旁的 LocaleEmulator 文件夹，缺少 "+f);
  var exe=Path.Combine(le,"LEProc.exe");
  var xml=new System.Xml.XmlDocument();xml.XmlResolver=null;
  using(var xr=System.Xml.XmlReader.Create(Path.Combine(le,"LEConfig.xml"),new System.Xml.XmlReaderSettings{DtdProcessing=System.Xml.DtdProcessing.Prohibit,XmlResolver=null}))xml.Load(xr);
  var profile=xml.SelectSingleNode("/LEConfig/Profiles/Profile[Location='ja-JP' and RunAsAdmin='false' and normalize-space(Parameter)='' and RunWithSuspend='false']/@Guid");
  Guid guid;
  if(profile==null||!Guid.TryParse(profile.Value,out guid))throw new InvalidDataException("未找到普通权限的日语转区配置。");
  string args="-runas "+guid.ToString("D")+" \""+game+"\"";
  var stem=Path.Combine(folder,Path.GetFileNameWithoutExtension(game)+" - 日区启动");
  string link=stem+".lnk";
  for(int n=2;File.Exists(link)||Directory.Exists(link);n++)link=stem+" ("+n+").lnk";
  var temp=Path.Combine(folder,Guid.NewGuid().ToString("N")+".lnk");
  dynamic shell=Activator.CreateInstance(Type.GetTypeFromProgID("WScript.Shell",true));
  dynamic shortcut=shell.CreateShortcut(temp);
  shortcut.TargetPath=exe;shortcut.Arguments=args;shortcut.WorkingDirectory=folder;
  shortcut.IconLocation=game+",0";shortcut.Description="使用日语环境启动 "+Path.GetFileName(game);
  shortcut.Save();
  dynamic check=shell.CreateShortcut(temp);
  if(!string.Equals((string)check.TargetPath,exe,StringComparison.OrdinalIgnoreCase)||(string)check.Arguments!=args||!string.Equals((string)check.WorkingDirectory,folder,StringComparison.OrdinalIgnoreCase))throw new IOException("快捷方式读回校验失败。");
  File.Move(temp,link);return link;
 }
 void JapaneseLink(){
  string path=Pick(false,"","游戏启动程序|*.exe");if(path==null)return;
  try{
   var result=MakeJapaneseLink(path);
   Msg("已生成日区快捷方式 · "+result);
   MessageBox.Show(this,"已保存到游戏 EXE 同目录：\n"+result+"\n\n适用于日文原版。GBK 汉化副本请直接启动，以免乱码。","日区启动");
  }catch(Exception ex){MessageBox.Show(this,ex.Message,"无法创建快捷方式",MessageBoxButtons.OK,MessageBoxIcon.Warning);}
 }

 public Lab(){
  Text="GameText Lab v1   /   游戏文本工坊";Font=new Font("Microsoft YaHei UI",10);BackColor=Color.FromArgb(245,248,249);
  ClientSize=new Size(1100,690);MinimumSize=new Size(1100,520);StartPosition=FormStartPosition.CenterScreen;
  var top=new Panel{Dock=DockStyle.Top,Height=164};Controls.Add(top);
  title.AutoEllipsis=true;title.SetBounds(22,12,335,36);jpLink=new Button{Text="日区快捷方式",BackColor=Color.FromArgb(20,105,99),ForeColor=Color.White,FlatStyle=FlatStyle.Flat};jpLink.SetBounds(366,10,148,36);jpLink.Click+=(s,e)=>JapaneseLink();top.Controls.Add(jpLink);txtConvert=new Button{Text="TXT 换字",BackColor=Color.FromArgb(20,105,99),ForeColor=Color.White,FlatStyle=FlatStyle.Flat};txtConvert.SetBounds(528,10,119,36);txtConvert.Click+=(s,e)=>ConvertFile();top.Controls.Add(txtConvert);variants.SetBounds(652,13,130,32);variants.Text="防乱码替换";top.Controls.Add(variants);keepAll.SetBounds(784,13,110,32);keepAll.Text="翻译不跳过";top.Controls.Add(keepAll);nativeMode.SetBounds(897,13,120,32);nativeMode.Text="原生中文";top.Controls.Add(nativeMode);title.Font=new Font(Font.FontFamily,15,FontStyle.Bold);title.Text="拖入 EXE 或目录查找文本";top.Controls.Add(title);
  variants.CheckedChanged+=(s,e)=>{if(job!=null)Msg("防乱码替换："+(variants.Checked?"已开启（自动替换为目标编码可用的相似字、拼音或 U+码位）":"已关闭（保持原译文；编码不支持时停止并提示）"));};
  variants.Checked=true;
  tips.SetToolTip(variants,"勾选后，导入译文或本地机翻会把目标编码不支持的字符替换为相似字、拼音或 U+码位；取消后严格保留原译文，并在编码失败时停止。");
  nativeMode.CheckedChanged+=(s,e)=>{variants.Checked=!nativeMode.Checked;variants.Enabled=!nativeMode.Checked&&!busy;if(job!=null)Msg("原生中文："+(nativeMode.Checked?"已开启（保留完整 Unicode；导入译文后点击「引擎中文化」）":"已关闭"));};
  tips.SetToolTip(nativeMode,"仅用于独立 XP3。开启后保留完整 Unicode 中文，不做相似字/拼音替换，并禁用防乱码替换；导入译文或机翻后点击「引擎中文化」，生成 additional.xp3 覆盖包和字体字符集修正的 EXE。适用于能读取 UTF-16LE BOM 脚本并会自动加载 additional.xp3 的 PuppetEngine / KiriKiri2 引擎。");
  mode.SetBounds(24,57,200,30);mode.DropDownStyle=ComboBoxStyle.DropDownList;mode.Items.AddRange(new[]{"自动识别编码","UTF-8","日文 Shift-JIS","UTF-16 LE","UTF-16 BE"});mode.SelectedIndex=0;
  han.SetBounds(242,56,175,30);han.Text="包含纯汉字（易误报）";
  compact.SetBounds(547,56,128,30);compact.Text="低内存机翻";top.Controls.Add(compact);gpu.CheckedChanged+=(s,e)=>compact.Enabled=gpu.Checked&&!busy;gpu.SetBounds(430,56,115,30);gpu.Text="GPU 加速";gpu.Checked=true;top.Controls.Add(gpu);hint.SetBounds(670,60,300,30);hint.Text="取消勾选使用 CPU";
  bar.SetBounds(20,99,1060,56);top.Controls.AddRange(new Control[]{mode,han,hint,bar});
  folder=Btn("目录找文本",Folder);scan=Btn("选 EXE/文件",Scan);export=Btn("2   导出 TXT",Export);ai=Btn("本地机翻",AI);stop=Btn("停止机翻",()=>{cancel=true;Msg(scanning?"正在停止扫描…":"正在保存已提交的句子，完成后停止…");});
  import=Btn("3   导入译文",Import);save=Btn("4   生成副本",Save);fill=Btn("4 中文回填",FillGame);logs=Btn("跳过详情",()=>MessageBox.Show(string.Join("\n",job.notes.Take(18))));
  diagnose=Btn("防乱码检查",()=>{string info=null;Msg("检查目标编码、容量与字体…");Work(()=>info=job.DisplayCheck(),()=>{Msg(job.Advice);ReviewVariants();MessageBox.Show(this,info,"中文显示检查");});});
  status.Dock=DockStyle.Bottom;status.Height=56;status.Padding=new Padding(18,5,12,5);status.TextAlign=ContentAlignment.MiddleLeft;Controls.Add(status);
  grid.Dock=DockStyle.Fill;grid.VirtualMode=true;grid.AllowUserToAddRows=false;grid.AllowUserToDeleteRows=false;grid.ReadOnly=true;grid.RowHeadersVisible=false;grid.BackgroundColor=Color.White;grid.BorderStyle=BorderStyle.None;grid.RowTemplate.Height=33;grid.ColumnHeadersHeight=36;grid.AlternatingRowsDefaultCellStyle.BackColor=Color.FromArgb(239,246,246);
  foreach(string label in new[]{"编号","来源 / 位置","编码","原文","译文预览"}){int k=grid.Columns.Add(label,label);grid.Columns[k].SortMode=DataGridViewColumnSortMode.NotSortable;grid.Columns[k].Width=new[]{78,260,110,300,300}[k];if(k>=3)grid.Columns[k].AutoSizeMode=DataGridViewAutoSizeColumnMode.Fill;}
   grid.CellValueNeeded+=(s,e)=>{int idx=page*PageSize+e.RowIndex;if(job==null||e.RowIndex<0||idx>=job.rows.Count)return;var r=job.rows[idx];e.Value=new[]{r.id.Substring(r.id.Length-6),r.location,job.rk?"日文 CP932":job.gdt?"ScriptMagic 日文":job.isf?"ISF 英文":r.enc.WebName,r.src,r.cn}[e.ColumnIndex];};
  Controls.Add(grid);grid.BringToFront();
  localize=new Button{Text="引擎中文化",BackColor=Color.FromArgb(20,105,99),ForeColor=Color.White,FlatStyle=FlatStyle.Flat};localize.FlatAppearance.BorderSize=0;localize.SetBounds(906,55,116,31);localize.Click+=(s,e)=>LocalizeEngine();top.Controls.Add(localize);
  tips.SetToolTip(localize,"把当前译文写成 UTF-16LE 覆盖包 additional.xp3，并把 EXE 的字体字符集从日文改为简体中文。需要先勾选「原生中文」并导入译文。");
  Msg("默认识别含假名的文本。请只处理有权修改的文件，所有输出另存。");Ready(true);
  foreach(Control target in new Control[]{this,grid,top,bar,status,title,hint})AcceptFiles(target);
  KeyPreview=true;
  var prev=new Button{Text="上一页"};var next=new Button{Text="下一页"};
  hint.SetBounds(755,59,66,28);hint.TextAlign=ContentAlignment.MiddleCenter;hint.Text="";
  prev.SetBounds(678,55,74,31);next.SetBounds(824,55,74,31);
  top.Controls.AddRange(new Control[]{prev,next});
  prev.Click+=(s,e)=>Page(page-1);next.Click+=(s,e)=>Page(page+1);
  pulse.Interval=400;pulse.Tick+=(s,e)=>{if(scanning)Msg((cancel?"正在停止":"正在检索")+" · "+scanLabel+" · "+(DateTime.UtcNow-started).TotalSeconds.ToString("0.0")+" 秒");};
  KeyDown+=(s,e)=>{if(!busy&&e.Control&&e.KeyCode==Keys.V){e.SuppressKeyPress=true;try{FromPath(Clipboard.ContainsFileDropList()?Clipboard.GetFileDropList()[0]:Clipboard.GetText());}catch(System.Runtime.InteropServices.ExternalException){Msg("剪贴板忙，请重试。");}}};
  FormClosing+=(s,e)=>{if(busy){cancel=true;e.Cancel=true;Msg("正在完成当前操作，请稍后关闭。");}};
 }
 [STAThread] public static void Main(string[] args){
  Application.EnableVisualStyles();Application.SetCompatibleTextRenderingDefault(false);
  Application.Run(new Lab());
 }
}
