# 五平台音源核查与星环音乐接入结果

核查日期：2026-11-10（北京时间）。本报告来自本机干净、未登录请求及官方网站脚本；没有使用用户账号 Cookies，没有复刻签名或验证码，没有绕过付费权限、风控或解密受保护歌曲。网页内部接口可访问，不等于正式开放授权，也不代表所有曲目可完整播放。

## 已实际接入的能力

|平台|统一搜索|内嵌音频|歌词|官方回退|
|---|---|---|---|---|
|网易云|可用，本机 .NET 返回20首|部分曲目返回有时效 MP3；无URL/权限不符不播放|可用|歌曲页|
|酷狗|旧移动公开接口可用，本机返回20首|部分免费曲目可用；付费字段拒绝时不播放|旧移动 LRC 可用|歌曲页|
|酷我|公开旧搜索可用，本机返回20首|本次新版播放接口拒绝，未接入|公开歌词可用|歌曲页|
|咪咕|当前PC网页搜索可用，本机返回20首|当前PC播放请求有加密协议，本次未得到可直接使用的明文音频|搜索返回的 lrcUrl|平台首页（未验证当前歌曲深链）|
|汽水|本次未找到可直接使用的匿名搜索|导入官方歌曲分享链接，保留平台给出的试听片段|逐句/逐字数据，播放器按片段偏移同步|官方歌曲分享页|

音乐页属于按需模块，打开音乐页才创建页面，首次点击播放才创建系统音频引擎。关闭主面板后可继续播放，点“停止并释放”可释放页面和引擎。收藏和最近播放只保存歌曲身份与元数据，不保存临时音频URL；搜索不会自动下载或播放歌曲。各来源ID分别保存，不混淆原唱、翻唱、现场、伴奏。

## 当前可调用的端点

### 网易云

- 搜索：GET https://music.163.com/api/search/get/web ，s=关键词、type=1、limit=20、offset=0。
- 详情：GET https://music.163.com/api/song/detail ，id=歌曲ID、ids=[歌曲ID]。
- 歌词：GET https://music.163.com/api/song/lyric ，id=歌曲ID、lv=1、kv=1、tv=-1。
- 播放：GET https://music.163.com/api/song/enhance/player/url/v1 ，ids=[歌曲ID]、level=standard、encodeType=mp3。
- 榜单候选：GET https://music.163.com/api/toplist ，本次匿名成功，尚未做榜单UI。

解析 data[].code、url、expi、br、time、freeTrialInfo。url为空时不能依据歌曲总时长判定可听；有freeTrialInfo时保留试听边界。测试《晴天》原唱ID186016返回url=null/code404；搜索返回的某些翻唱/弦乐版本则提供音频。不能把某个翻唱可听误称为原唱可听。一个测试音频HEAD为200、audio/mpeg。

来源：官网首页公开加载的 core_d6d4797f1d4a94aa615ceca52518c8a3.js；保存于 netease/site-0.js。静态发现和实际匿名请求分别记录。官方合作入口：https://developer.music.163.com/st/developer/ ，与上述网页内部接口不同。

### 酷狗

- 搜索：GET https://mobiles.kugou.com/api/v3/search/song ，keyword=关键词、page=1、pagesize=20、showtype=1。
- 音频：GET https://m.kugou.com/app/i/getSongInfo.php ，cmd=playInfo、hash=歌曲hash。
- 歌词：GET https://m.kugou.com/app/i/krc.php ，cmd=100、hash=歌曲hash、timelength=毫秒。
- 搜索建议候选：https://searchtip.kugou.com/getSearchTip ，未做建议词UI。

返回hash/album_audio_id/songname/singername/duration/album_name；播放需同时检查status、pay_type和url。privilege是平台位字段，不能仅因其数值8就认定歌曲收费。免费样本status1、pay_type0、privilege8、190秒、128kbps、有URL；付费对照status0、pay_type3、privilege10、url为空。当前桌面/v2/search/song要求签名，/play/songinfo返回风控提示；没有实现这两条路径的绕过。

官方静态源：https://m.kugou.com/v3/static/js/search/index-realuse.min.js 、https://www.kugou.com/yy/static/js/play/playbyAudio.js 。正式合作入口：https://open.kugou.com/docs/open-player/ 。详情见 kugou/findings.md 和 evidence.json。

### 酷我

- 搜索：GET https://www.kuwo.cn/search/searchMusicBykeyWord ，all=关键词、pn=0、rn=20、vipver=1、client=kt、ft=music、cluster=0、strategy=2012、encoding=utf8、rformat=json、mobi=1、issubtitle=1、show_copyright_off=1。
- 歌词：GET https://www.kuwo.cn/openapi/v1/www/lyric/getlyric ，musicId=rid、httpsStatus=1。
- 官网：https://www.kuwo.cn/play_detail/{rid}。

搜索返回abslist，MUSICRID去掉MUSIC_前缀，字段SONGNAME/ARTIST/ALBUM/DURATION；歌词data.lrclist含time秒和lineLyric。新版musicInfo/playUrl/榜单/歌单JSON请求返回The request is illegal，本次未复刻Secret。两条成功接口未返回ACAO，所以使用桌面.NET客户端调用，不能直接宣称浏览器跨域可用。详情见 kuwo/report.md。

### 咪咕

- 搜索：GET https://app.u.nf.migu.cn/pc/resource/song/item/search/v1.0 ，text=关键词、pageNo=1、pageSize=20。
- 搜索建议候选：GET https://app.u.nf.migu.cn/pc/resource/content/tone_search_suggest/v1.0 ，text=关键词。
- 热门入口：GET https://app.u.nf.migu.cn/pc/bmw/hot-search/hot-search/v1.0 ，成功但主要含导航。
- 歌词：搜索结果中的lrcUrl；contentId、songId、copyrightId不能混用。
- 播放候选：官网SDK的/strategy/pc/listen/v2.0 ，参数contentId/copyrightId/resourceType/netType/toneFlag/scene，并显式encrypt:true。直接对c.musicapp.migu.cn请求返回加密形式，不把它当明文音频。app.u下同形请求失败，不接入播放。

当前首页跳转/v5，公开脚本 main-4f72ecaf.js 和 @migusdk-617e3513.js 保存于 migu/site-0.js、site-1.js。正式开放合作：https://open.migu.cn/portal/ 。其公开协议说明签约前接口及音乐内容仅限测试使用：https://open.migu.cn/portal/view/base/protocol.do 。

### 汽水

- 导入：https://www.qishui.com/share/track?track_id={ID} 。
- 页面loader：同URL追加 __loader=track_page&__ssrDirect=true 。
- 读取audioWithLyricsOption：trackName/artistName/url/coverURL/duration/offsetStart/offsetDuration/previewStart/previewEnd/lyrics/encrypt/group_playable_level。

实测样本7541637397965064207：原曲214.419秒、片段60.001秒、offsetStart143.04、付费组pay、encrypt=false。返回音频HEAD200、audio/mp4。不能把原曲时长误当成可播放片段时长，歌词使用片段播放时间+offsetStart定位。播放器不会将付费组没有明确试听边界的URL当作全曲。仅接受汽水官方HTTPS歌曲分享页，不接受活动share_id冒充歌曲ID。详情见 qishui/REPORT.md。

## 验证与局限

- 真实.NET网络检查：四站搜索、网易云/酷狗样本音频解析、汽水试听导入均通过，结果见发布包music-network-checks.json。
- 逻辑检查覆盖来源ID隔离、缺失音频、会员限制、试听边界、歌词偏移、加密资源回退和引擎按需创建。
- 系统引擎使用本机生成的静音WAV验证实际解码、暂停、恢复和定位，不以HEAD代替实际解码验证。
- 已用Windows媒体引擎静音开始解码网易云返回的MP3样本，读取时长270.792秒。未逐曲完整播放验证；HEAD和服务器元数据只能验证样本，不证明全部音源稳定可听。接口没有长期可用承诺，地区、账号、版权、网络及平台调整可能改变结果。
- 元数据HTTP客户端使用直连国内站点，未使用系统代理或用户Cookies。正常网页和媒体播放仍受本机系统网络环境影响。

REA静态证据（部分覆盖，未执行网页脚本）：网易云parent ev_d8e941112ce02fb6bb2351f294899eddea6d3acea7b7011230fe6745cdebdaec；咪咕parent ev_ee1ced5c798c85d54719c67a51fdc218506962790a80ec98996c5ecd19c6b644；酷我parent ev_539eeb39c44471dc8d9749a323f3388f41d15c2b13e10d7e60a803e387f3b895。部分大脚本触达分析资源上限，不能用静态未发现来证明接口不存在。
