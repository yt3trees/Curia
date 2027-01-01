using System.IO;
using System.Net.Http;
using System.Reflection;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Curia.Models;
using Curia.Services;
using Curia.Services.Agent.Tools;

var liveFixture = args.Length == 1 && args[0] is "--demo" or "--demo-followup" or "--demo-due";
var bridgeTest = args is ["--bridge-test"];
var root = bridgeTest ? Path.GetFullPath(Path.Combine("obj","bridge-"+Guid.NewGuid().ToString("N")[..8])) :
    liveFixture ? Path.Combine(Path.GetTempPath(), "CuriaBridgeFixture01a2b6e4") :
    Path.Combine(AppContext.BaseDirectory, "fixtures", Guid.NewGuid().ToString("N"));
var config = new ConfigService(Path.Combine(root, "settings"));
var projects = Path.Combine(root, "projects");
var demo = Path.Combine(projects, "Demo");
Directory.CreateDirectory(demo);
config.SaveSettings(new AppSettings { LocalProjectsRoot = projects, CloudSyncRoot = Path.Combine(root,"cloud"), ObsidianVaultRoot = Path.Combine(root, "vault"), AiEnabled = false });
var original = "Private context. Outdated date 2020-01-01.";
foreach (var stream in new[] { "quote", "other" })
{
    var dir = Directory.CreateDirectory(Path.Combine(demo, "_ai-context/context/workstreams", stream));
    File.WriteAllText(Path.Combine(dir.FullName,"current_focus.md"), original);
}
var discovery = new ProjectDiscoveryService(config);
var project = (await discovery.GetProjectInfoListAsync()).Single();
var encoding = new FileEncodingService();
var paths = new CollaborationPaths(config);
var queue = new TodayQueueService(config, encoding);
var commands = new TaskCommandService(discovery,queue,encoding,config,paths);
var capture = new CaptureService(new LlmClientService(config),config,encoding,discovery,commands,paths);
var parser = new AsanaTaskParser();
var sync = new AsanaSyncService(config);
MemoryService Create() => new(config, discovery, paths, commands, sync, parser);
using var memory = Create();
void Check(bool ok, string label)
{
    if (!ok) throw new Exception(label);
    Console.WriteLine("PASS " + label);
}

if (liveFixture || bridgeTest)
{
    var pathForDemo = paths.Tasks(project, "quote");
    Directory.CreateDirectory(Path.GetDirectoryName(pathForDemo)!);
    if (!File.Exists(pathForDemo))
        File.WriteAllText(pathForDemo,"## In Progress\n- [ ] Sample (Due: 2027-01-08) <!-- local:aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa -->\n");
    if (args[0] == "--demo-due")
    {
        var task = queue.ParseTasksFromProject(project).Single();
        var changeDue = await commands.ApplyAsync(task, "change_due", "2027-01-11");
        Check(changeDue.Success, "one deadline change");
    }
    var live = memory.Refresh(project,"quote",new MemoryOptions(demo,true,true,false,true,true));
    if (args[0] == "--demo-followup")
        live = memory.Refresh(project,"quote",selected:live.Entries.Single(e=>e.State=="Review" && e.Note.Supersedes!=null),action:"Follow-up");
    Console.WriteLine(MemoryService.Install(project,"quote",live,new AgentHubService(config)));
    Console.WriteLine(live.Resume);
    if (bridgeTest)
    {
        Console.WriteLine($"Work root: {demo}");
        Console.WriteLine($"Bridge: {Path.Combine(live.Folder,"bridge")}");
        // Run the production background poller. No UI or manual refresh during the conversation.
        memory.Start();
        await Task.Delay(TimeSpan.FromMinutes(15));
    }
    return;
}

const string row = "- [ ] [Owner] 見積を確認 (Due: 2027-01-08) [High] [[Asana](https://app.asana.com/0/0/12345)]";
Check(parser.Parse(row).NotStarted.Single().Id == "12345" && TaskRow.Parse("- [ ] Name [id:12345]").Id == "12345", "URL, legacy ID and priority");
Check(!TaskRow.Parse(row + " [id:123]").Writable && !TaskRow.Parse("- [ ] [Owner] missing").Writable, "conflicting and missing ID");
foreach (var stream in new[] {"quote","other"})
    Check((await capture.CreateLocalTaskAsync(new() { Summary="Private title", ProjectName="Demo", WorkstreamHint=stream }, "fixture")).Success, "create in " + stream);
TodayQueueTask Current() => queue.ParseTasksFromProject(project).Single(t => t.WorkstreamId == "quote");
var first = Current();
queue.SnoozeTask(first.SnoozeKey, DateTime.Today.AddDays(5), "Private reason");
Check(queue.Reason(first.SnoozeKey) == "Private reason", "personal reminder reason");
Check(queue.CheckAgain(first.SnoozeKey) == DateTime.Today.AddDays(5) && Current().Row.Due == "", "private check-in independent from due date");
var tool = new ChangeTaskDueTool(commands);
JsonObject Ref(TodayQueueTask t) => new() { ["task_id"]=t.Row.Id, ["version"]=t.Row.Version, ["project"]="Demo", ["workstream"]="quote" };
var args1 = Ref(first);
args1["due_on"] = "2027-01-08";
var change = await tool.ExecuteAsync(args1, default);
Check(change.Success && Current().Row.Due == "2027-01-08", "Agent Chat deadline " + change.Content);
Check(!(await commands.ApplyAsync(first,"change_due","2027-01-10")).Success, "concurrent deadline conflict");
Check(queue.ParseTasksFromProject(project).Single(t => t.WorkstreamId=="other").Row.Due == "", "workstream isolation");
var legacyPath = paths.Tasks(project, "");
Directory.CreateDirectory(Path.GetDirectoryName(legacyPath)!);
File.WriteAllText(legacyPath, "## In Progress\n- [ ] Legacy task\n");
var legacy = queue.ParseTasksFromProject(project).Single(t=>t.WorkstreamId == null);
var legacyDone = await commands.ApplyAsync(legacy, "complete");
Check(legacyDone.Success && (await commands.ApplyAsync(legacy, "undo", undo:legacyDone)).Success &&
    File.ReadAllText(legacyPath)=="## In Progress\n- [ ] Legacy task\n","legacy completion and undo");
var options = new MemoryOptions(demo,true,true,false,true,true);
var snapshot = memory.Refresh(project,"quote", options);
Check(snapshot.Resume.Contains(first.Row.Id) && snapshot.Resume.Contains("2027-01-08") && !snapshot.Resume.Contains("Private"),"shared resume allowlist");
var sharedRoot = false;
try { memory.Refresh(project,"other",new MemoryOptions(demo,true,true,false,true,true)); }
catch(IOException ex) { sharedRoot = ex.Message.Contains("already assigned"); }
Check(sharedRoot && !Directory.Exists(memory.Folder(project,"other")),"second workstream cannot register same root");
Check((await commands.ApplyAsync(Current(),"change_due")).Success && Current().Row.Due == "", "clear due");
var context = await new GetProjectContextTool(discovery, encoding, memory, paths).ExecuteAsync(new JsonObject
    { ["project"]="Demo", ["workstream"]="quote", ["sections"]=new JsonArray("resume") },default);
Check(context.Success && context.Content.Contains(first.Row.Id) && !context.Content.Contains("Private reason"),"agent resume scope");
Check((await commands.ApplyAsync(Current(),"rename",newTitle:"Renamed")).Success && Current().Title=="Renamed" &&
    (await commands.ApplyAsync(Current(),"rename",newTitle:"Private title")).Success,"rename by ID");
var prior = Current();
var completion = await commands.ApplyAsync(prior,"complete");
Check(completion.Success && queue.ParseTasksFromProject(project).Count == 2, "complete only selected ID");
Check((await commands.ApplyAsync(prior,"undo",undo:completion)).Success && Current().Row.Id == first.Row.Id, "undo");
var intake = Path.Combine(snapshot.Folder, "bridge/intake");
var json = new JsonSerializerOptions { PropertyNamingPolicy=JsonNamingPolicy.SnakeCaseLower };
void Send(string id, string summary, string scope = "Demo", string[]? evidence = null)
{
    var e = new MemoryEvent(1,id,"handoff","claude_code",new(scope,"quote"),summary,"reported",evidence ?? []);
    File.WriteAllText(Path.Combine(intake,id+".json"),JsonSerializer.Serialize(e,json));
}
for (int i=0; i<7; i++) Send("id"+i, "Decision "+i);
Send("repeat","Decision 2");
Send("wrong","Private","Elsewhere");
Send("escape","Private", evidence:["../bad"]);
Send("secret","password=invalid");
File.WriteAllText(Path.Combine(intake,"partial.json"),"{");
var a = memory.Refresh(project,"quote");
Check(a.Entries.Count == 7 && !a.Resume.Contains("Private"), "7 events, duplicate, scope, incomplete JSON, path, secret");
// The reason shown for each record must match what is really written to the resume.
void CheckDelivery(MemorySnapshot s, string label) => Check(
    s.Entries.All(e => e.Delivery != "" && e.IsDelivered == s.Resume.Contains("- " + e.Note.RequestId + " v")) &&
    s.Delivered.Select(e => e.Note.RequestId).SequenceEqual(s.Entries.Where(e => e.IsDelivered)
        .OrderBy(e => s.Resume.IndexOf("- " + e.Note.RequestId + " v", StringComparison.Ordinal)).Select(e => e.Note.RequestId)), label);
CheckDelivery(a, "delivery reasons match resume");
Check(a.Delivered.Single().Delivery == "Focus" && a.Entries.Count(e => e.Delivery == "Unrelated") == 6 && a.IntakeErrors.Count > 0 &&
    !File.ReadAllText(Path.Combine(snapshot.Folder,"ledger.json")).Contains("delivery"), "resume point, unrelated records and unsaved reasons");
Send("id0","Conflict");
using var restarted = Create();
var b = restarted.Refresh(project,"quote");
Check(b.Entries.Count == 7 && !b.Resume.Contains("Conflict"), "restart and ID conflict");
var reviewed = restarted.Refresh(project,"quote",selected:b.Entries.First(),action:"Fact");
Check(File.ReadAllText(Path.Combine(snapshot.Folder,"MEMORY.md")).Contains("Fact"), "approve and reindex");
CheckDelivery(reviewed, "delivery reasons after approval");
Check(reviewed.Entries.First().Delivery == "Related", "approved record joins the resume");
var approvedOne = reviewed.Entries.First();
var held = memory.Refresh(project,"quote",selected:approvedOne,action:"Hold");
CheckDelivery(held, "delivery reasons after stop sharing");
Check(held.Entries.First() is { Delivery: "Held", State: "Approved" } && held.Entries.First().Version == approvedOne.Version &&
    memory.Refresh(project,"quote").Entries.First().Held, "stopped record keeps its state and stays out");
var heldFocus = memory.Refresh(project,"quote",selected:held.Delivered[0],action:"Hold");
CheckDelivery(heldFocus, "another record leads after stopping the resume point");
memory.Refresh(project,"quote",selected:heldFocus.Entries.Single(e => e.Note.RequestId == held.Delivered[0].Note.RequestId),action:"Unhold");
var shared = memory.Refresh(project,"quote",selected:held.Entries.First(),action:"Unhold");
Check(shared.Resume == reviewed.Resume || shared.Resume[shared.Resume.IndexOf('\n')..] == reviewed.Resume[reviewed.Resume.IndexOf('\n')..], "share again restores the resume");
Check(!File.ReadAllText(Path.Combine(snapshot.Folder,"ledger.json")).Contains("\"held\""), "held flag saved only while used");
var takenOut = shared.Entries.First();
MemorySnapshot AiHold(string holdId, int version, string recordId)
{
    var request = new MemoryEvent(1, holdId, "hold", "claude_code", takenOut.Note.Scope, "The user finished this", "reported", [],
        ExpectedVersion: version, FollowUp: recordId);
    File.WriteAllText(Path.Combine(snapshot.Folder,"bridge/intake",holdId+".json"), JsonSerializer.Serialize(request, json));
    return memory.Refresh(project,"quote");
}
MemoryEntry Taken(MemorySnapshot s) => s.Entries.Single(e => e.Note.RequestId == takenOut.Note.RequestId);
var countBefore = shared.Entries.Count;
var changedHold = AiHold("ai-hold-old", takenOut.Version + 1, takenOut.Note.RequestId);
Check(!Taken(changedHold).Held && changedHold.IntakeErrors.Count > shared.IntakeErrors.Count, "AI cannot take out a changed record");
File.Delete(Path.Combine(snapshot.Folder,"bridge/intake/ai-hold-old.json"));
var unknownHold = AiHold("ai-hold-unknown", 1, "no-such-record");
Check(unknownHold.IntakeErrors.Count > shared.IntakeErrors.Count, "AI cannot take out an unknown record");
File.Delete(Path.Combine(snapshot.Folder,"bridge/intake/ai-hold-unknown.json"));
var aiHeld = AiHold("ai-hold-1", takenOut.Version, takenOut.Note.RequestId);
Check(Taken(aiHeld) is { IsHeldByAi: true, Delivery: "Held", State: "Approved", HeldBy.Summary: "The user finished this" } &&
    !aiHeld.Resume.Contains(takenOut.Text) && aiHeld.Entries.Count == countBefore, "AI takes a record out and it is kept with the reason");
var restored = memory.Refresh(project,"quote",selected:Taken(aiHeld),action:"Unhold");
Check(Taken(restored) is { Held: false, HeldBy: null, Keep: true } && restored.Resume.Contains(takenOut.Text), "user turns the record back on");
Check(!Taken(AiHold("ai-hold-2", takenOut.Version, takenOut.Note.RequestId)).Held, "AI cannot take out what the user turned back on");
var excluded = Taken(memory.Refresh(project,"quote"));
memory.Refresh(project,"quote",selected:excluded,action:"Exclude");
Check(!memory.Refresh(project,"quote").Resume.Contains(excluded.Text), "exclusion survives regeneration");
Check(memory.Refresh(project,"quote").Entries.First().Delivery == "Closed", "excluded record explains why it is not shared");
Check(File.ReadAllText(project.Workstreams.Single(w=>w.Id=="quote").FocusFile!) == original, "handwritten focus unchanged");
var path = paths.Tasks(project, "quote");
var write = typeof(AsanaSyncService).GetMethod("WriteSnapshot", BindingFlags.Static|BindingFlags.NonPublic)!;
File.WriteAllText(path,"# Asana Tasks: Demo\n## In Progress\n"+row+"\n    - <!-- Memo area for 12345 -->\n    memo\n"+Current().SourceLine+"\n", Encoding.Unicode);
Action<StreamWriter,Dictionary<string,string>> render = (w,m) => w.WriteLine("# Asana Tasks: Demo\n## In Progress\n"+row+"\n    - <!-- Memo area for 12345 -->\n"+m["12345"].TrimEnd());
for(int i=0;i<2;i++) write.Invoke(null,[path,render]);
var (mixed,enc) = encoding.ReadFile(path);
Check(enc == "UTF16LE" && !mixed.Contains('\r') && mixed.Split("memo").Length==2 && mixed.Split("Private title").Length==2,"mixed sync twice, encoding, memo");
var child = "    - [ ] [Owner] Child task (Due: 2027-01-09) [[Asana](https://app.asana.com/0/0/67890)]";
File.WriteAllText(path,"# Asana Tasks: Demo\n## In Progress\n"+row+"\n"+child+"\n    - <!-- Memo area for 12345 -->\nlocal memo\n"+queue.ParseTasksFromProject(project).Single(t=>t.IsLocalOnly && t.WorkstreamId=="quote").SourceLine+"\n", Encoding.Unicode);
Action<StreamWriter,Dictionary<string,string>> renderChild = (w,m) => w.WriteLine("# Asana Tasks: Demo\n## In Progress\n"+row+"\n"+child+"\n    - <!-- Memo area for 12345 -->\n"+m["12345"].TrimEnd());
for(int i=0;i<2;i++) write.Invoke(null,[path,renderChild]);
var (mixedChild,encChild) = encoding.ReadFile(path);
Check(encChild=="UTF16LE" && !mixedChild.Contains('\r') && mixedChild.Split(child).Length==2 && mixedChild.Split("local memo").Length==2 && mixedChild.Split("Private title").Length==2,"mixed sync with Asana child and local memo");
var result = new GetTasksTool(discovery,queue,parser);
foreach (var scope in new[]{"today_queue","project"})
{
    var found = await result.ExecuteAsync(new JsonObject {["scope"]=scope,["project"]="Demo"},default);
    Check(found.Content.Contains("12345") && found.Content.Contains(first.Row.Id), "get_tasks " + scope);
}
var hub = new AgentHubService(config);
var legacyEnumJson = new JsonSerializerOptions { PropertyNameCaseInsensitive = true, Converters = { new CuriaEnumConverterFactory() } };
Check(JsonSerializer.Deserialize<AgentHubState>("{\"AgentDeployments\":[{\"CliTargets\":[\"Gemini\"]}]}", legacyEnumJson)!
        .AgentDeployments[0].CliTargets[0] == CliTarget.Antigravity,
    "legacy Gemini enum alias");
var legacyProfile = JsonSerializer.Deserialize<GlobalDeploymentProfile>(
    "{\"GeminiBasePath\":\"x\",\"GeminiRuleFilePath\":\"y\"}", legacyEnumJson)!;
Check(legacyProfile.AntigravityBasePath == "x" && legacyProfile.AntigravityRuleFilePath == "y",
    "legacy Gemini profile alias");
// Agent Hub skills: config is isolated by ConfigService(root) and CloudSyncRoot. Skill folders go to the system temp
// directory, outside the repo, so the git exclude lookup cannot reach the real repository.
var deployService = new AgentDeploymentService(config);
var skillFolder = Path.Combine(Path.GetTempPath(), "curia-skill-check-" + Guid.NewGuid().ToString("N")[..8]);
var skGlobalRoot = Path.Combine(Path.GetTempPath(), "curia-skill-global-" + Guid.NewGuid().ToString("N")[..8]);
Directory.CreateDirectory(skillFolder);
var skillTarget = deployService.CreateFolderTarget(skillFolder);
string MakeSkillSource(string skillName, string folderName)
{
    var dir = Path.Combine(root, "skill-src", folderName);
    Directory.CreateDirectory(dir);
    File.WriteAllText(Path.Combine(dir, "SKILL.md"), $"---\nname: {skillName}\ndescription: fixture\n---\nBody\n");
    File.WriteAllText(Path.Combine(dir, "README.md"), "# Readme\n");
    return dir;
}
var skImported = hub.ImportFromDirectory(MakeSkillSource("Shared Demo", "shared-demo"), overwrite: false);
Check(skImported.SkillsImported == 1 && skImported.AgentsImported == 0 && skImported.Errors.Count == 0,
    "skill folder with README.md imports one skill and no agents (ImportFromDirectory)");
var skPicked = hub.ImportSkillsFromDirectories(new[] { MakeSkillSource("Picked Demo", "picked-demo") }, overwrite: false);
Check(skPicked.SkillsImported == 1 && skPicked.AgentsImported == 0 && skPicked.Errors.Count == 0,
    "skill folder with README.md imports one skill and no agents (ImportSkillsFromDirectories)");
var skNoSkill = Path.Combine(root, "no-skill");
Directory.CreateDirectory(skNoSkill);
File.WriteAllText(Path.Combine(skNoSkill, "README.md"), "# No skill here\n");
var skMissing = hub.ImportSkillsFromDirectories(new[] { skNoSkill }, overwrite: false);
Check(skMissing.SkillsImported == 0 && skMissing.Errors.Count == 1 && skMissing.Errors[0].Contains("SKILL.md"),
    "folder without SKILL.md reports an error");
var skDef = hub.GetSkillDefinitions().FirstOrDefault(s => s.Name == "Shared Demo")
    ?? throw new Exception("Imported skill Shared Demo is missing");
var skAgentsDir = Path.Combine(skillFolder, ".agents", "skills", skDef.Id);
var skCodexHomeDir = Path.Combine(skillFolder, ".codex", "skills", skDef.Id); // Curia never reads, writes or deletes this
deployService.DeploySkill(skillTarget, skDef, CliTarget.Codex);
Check(File.Exists(Path.Combine(skAgentsDir, "SKILL.md")), "Codex skill installs to .agents/skills");
Check(deployService.GetSkillSharingClis(skillTarget, skDef, CliTarget.Codex).SequenceEqual(new[] { CliTarget.Codex, CliTarget.Antigravity }),
    "Codex skill reports Antigravity as sharing its directory");
Check(deployService.IsSkillDeployed(skillTarget, skDef, CliTarget.Antigravity)
    && !deployService.IsSkillDeployed(skillTarget, skDef, CliTarget.Claude),
    "Antigravity reports the shared .agents skill as installed");
deployService.UndeploySkill(skillTarget, skDef, CliTarget.Antigravity);
Check(!Directory.Exists(skAgentsDir) && !deployService.IsSkillDeployed(skillTarget, skDef, CliTarget.Codex),
    "undeploying Antigravity also clears the shared skill for Codex");
Directory.CreateDirectory(skCodexHomeDir);
File.WriteAllText(Path.Combine(skCodexHomeDir, "SKILL.md"), "copy in .codex/skills");
Check(!deployService.IsSkillDeployed(skillTarget, skDef, CliTarget.Codex)
    && !deployService.IsSkillDeployed(skillTarget, skDef, CliTarget.Antigravity),
    "a copy only in .codex/skills is not reported as installed");
deployService.DeploySkill(skillTarget, skDef, CliTarget.Codex);
Check(File.Exists(Path.Combine(skAgentsDir, "SKILL.md"))
    && File.ReadAllText(Path.Combine(skCodexHomeDir, "SKILL.md")) == "copy in .codex/skills",
    "Codex install writes .agents/skills and leaves the .codex/skills copy intact");
deployService.UndeploySkill(skillTarget, skDef, CliTarget.Antigravity);
Check(!Directory.Exists(skAgentsDir) && File.Exists(Path.Combine(skCodexHomeDir, "SKILL.md")),
    "undeploying Antigravity removes only the .agents copy and leaves the .codex/skills copy intact");
deployService.DeploySkill(skillTarget, skDef, CliTarget.Codex);
deployService.UndeploySkill(skillTarget, skDef, CliTarget.Codex);
Check(!Directory.Exists(skAgentsDir) && !deployService.IsSkillDeployed(skillTarget, skDef, CliTarget.Codex)
    && File.ReadAllText(Path.Combine(skCodexHomeDir, "SKILL.md")) == "copy in .codex/skills",
    "installing then undeploying Codex leaves the .codex/skills copy intact (folder scope)");

// Global scope: CodexBasePath ending in .codex maps to <parent>/.agents/skills; Antigravity keeps its own folder.
var skGlobalProfile = new GlobalDeploymentProfile
{
    Id = "skill-check",
    CodexBasePath = Path.Combine(skGlobalRoot, ".codex"),
    AntigravityBasePath = Path.Combine(skGlobalRoot, "gemini"),
    ClaudeBasePath = Path.Combine(skGlobalRoot, "claude"),
    CopilotBasePath = Path.Combine(skGlobalRoot, "copilot"),
};
var skGlobal = deployService.CreateGlobalTarget(skGlobalProfile);
var skGlobalAgentsDir = Path.Combine(skGlobalRoot, ".agents", "skills", skDef.Id);
var skGlobalCodexHomeDir = Path.Combine(skGlobalRoot, ".codex", "skills", skDef.Id); // Curia never reads, writes or deletes this
deployService.DeploySkill(skGlobal, skDef, CliTarget.Codex);
Check(File.Exists(Path.Combine(skGlobalAgentsDir, "SKILL.md")),
    "global Codex skill installs to <parent of .codex>/.agents/skills");
Check(!deployService.IsSkillDeployed(skGlobal, skDef, CliTarget.Antigravity)
    && deployService.GetSkillSharingClis(skGlobal, skDef, CliTarget.Codex).SequenceEqual(new[] { CliTarget.Codex }),
    "global Antigravity state is unaffected by the Codex install");
deployService.UndeploySkill(skGlobal, skDef, CliTarget.Codex);
Directory.CreateDirectory(skGlobalCodexHomeDir);
File.WriteAllText(Path.Combine(skGlobalCodexHomeDir, "SKILL.md"), "copy in .codex/skills");
Check(!deployService.IsSkillDeployed(skGlobal, skDef, CliTarget.Codex)
    && !deployService.IsSkillDeployed(skGlobal, skDef, CliTarget.Antigravity),
    "global: a copy only in .codex/skills is not reported as installed");
deployService.DeploySkill(skGlobal, skDef, CliTarget.Codex);
deployService.UndeploySkill(skGlobal, skDef, CliTarget.Codex);
Check(!Directory.Exists(skGlobalAgentsDir) && !deployService.IsSkillDeployed(skGlobal, skDef, CliTarget.Codex)
    && File.ReadAllText(Path.Combine(skGlobalCodexHomeDir, "SKILL.md")) == "copy in .codex/skills",
    "global: installing then undeploying Codex leaves the .codex/skills copy intact");
var skNoAntigravity = deployService.CreateGlobalTarget(new GlobalDeploymentProfile
{
    Id = "skill-check-no-antigravity",
    CodexBasePath = Path.Combine(skGlobalRoot, "codex-only", ".codex"),
    AntigravityBasePath = "",
});
deployService.DeploySkill(skNoAntigravity, skDef, CliTarget.Codex);
Check(File.Exists(Path.Combine(skGlobalRoot, "codex-only", ".agents", "skills", skDef.Id, "SKILL.md")),
    "global Codex install does not throw when the Antigravity base path is empty");
deployService.UndeploySkill(skNoAntigravity, skDef, CliTarget.Codex);
Directory.Delete(skillFolder, recursive: true);
Directory.Delete(skGlobalRoot, recursive: true);
Console.WriteLine("Fixture: "+root);
Console.WriteLine("Connection: "+snapshot.Folder);
snapshot = memory.Refresh(project,"quote");
Check(MemoryService.Install(project,"quote",snapshot,hub,checkOnly:true).Contains("Missing") &&
    !File.Exists(Path.Combine(demo,"CLAUDE.md")), "diagnostics do not install files");
string[] tools = ["claude", "copilot", "codex", "antigravity"];
var before = MemoryService.CheckSetup(project,"quote",snapshot,hub);
Check(tools.All(t => !before.Ready(t)) && !File.Exists(Path.Combine(demo,"CLAUDE.md")), "setup check per tool before install");
var installed = MemoryService.Install(project,"quote",snapshot,hub);
Check(MemoryService.Install(project,"quote",snapshot,hub,checkOnly:true).Contains("passed"), "local connection check");
var skillPath = Path.Combine(snapshot.Options.Root,".claude/skills/curia-remember/SKILL.md");
var currentSkill = File.ReadAllText(skillPath);
using (var git = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("git",
    "show d2ce2ae:./Assets/ContextCompressionLayer/skills/curia-remember/SKILL.md")
    { RedirectStandardOutput = true, StandardOutputEncoding = System.Text.Encoding.UTF8 })!)
{
    var earlier = git.StandardOutput.ReadToEnd();
    git.WaitForExit();
    File.WriteAllText(skillPath, earlier);
    Check(git.ExitCode == 0 && MemoryService.Install(project,"quote",snapshot,hub,checkOnly:true).Contains("Missing") &&
        File.ReadAllText(skillPath) == earlier, "check reports an earlier skill without changing it");
    MemoryService.Install(project,"quote",snapshot,hub);
    Check(File.ReadAllText(skillPath) == currentSkill, "setup updates an unedited earlier skill");
    File.WriteAllText(skillPath, earlier + "\nMy own rule");
    MemoryService.Install(project,"quote",snapshot,hub);
    Check(File.ReadAllText(skillPath).EndsWith("My own rule"), "setup keeps an edited skill");
    File.WriteAllText(skillPath, currentSkill);
    var hubSkill = Path.Combine(hub.SkillsDir,"curia-remember/SKILL.md");
    File.WriteAllText(hubSkill, earlier);
    hub.EnsureBuiltInSkills(collaborationOnly: true);
    var hubUpdated = File.ReadAllText(hubSkill).Trim() == currentSkill.Trim();
    File.WriteAllText(hubSkill, earlier + "\nMy own rule");
    hub.EnsureBuiltInSkills(collaborationOnly: true);
    Check(hubUpdated && File.ReadAllText(hubSkill).EndsWith("My own rule"), "Agent Hub updates only an unedited earlier skill");
    File.WriteAllText(hubSkill, currentSkill);
}
var after = MemoryService.CheckSetup(project,"quote",snapshot,hub);
Check(tools.All(after.Ready) && !(after with { Missing = new HashSet<string> { "AGENTS.md" } }).Ready("codex") &&
    (after with { Missing = new HashSet<string> { "AGENTS.md" } }).Ready("claude"), "setup check per tool after install");
Check(File.ReadAllText(Path.Combine(demo,".claude/skills/curia-resume/SKILL.md")).Contains("curia-resume")
    && File.Exists(Path.Combine(demo,".agents/skills/curia-resume/SKILL.md"))
    && File.Exists(Path.Combine(demo,".agents/skills/curia-remember/SKILL.md"))
    && File.Exists(Path.Combine(demo,".claude/skills/curia-task/SKILL.md"))
    && File.Exists(Path.Combine(demo,".agents/skills/curia-task/SKILL.md"))
    && File.Exists(Path.Combine(demo,".github/copilot-instructions.md"))
    && File.Exists(Path.Combine(demo,"AGENTS.md"))
    && File.Exists(Path.Combine(demo,".agents/rules/curia.local.md")), "Agent Hub embedded deployment");
snapshot = memory.Refresh(project,"quote");
var local = queue.ParseTasksFromProject(project).Single(t=>t.IsLocalOnly && t.WorkstreamId=="quote");
var call = typeof(MemoryService).GetMethod("Call",BindingFlags.NonPublic|BindingFlags.Static)!;
void Propose(string request,string due)
{
    var payload = new JsonObject { ["request_id"]=request,["source"]="local",["operation"]="change_due",["id"]=local.Row.Id,
        ["version"]=local.Row.Version, ["due_on"]=due };
    call.Invoke(null,[snapshot.Folder,"propose_task_change",payload]);
}
Propose("one","2027-01-11");
Propose("one","2027-01-11");
Propose("two","2027-01-12");
Propose("three","2027-01-13");
var pending = MemoryService.Proposals(snapshot);
Check(pending.Count==3 && !File.ReadAllText(path).Contains("2027-01-11"),"proposals deduplicated, approval required");
foreach(var id in new[]{"one","two","three"})
    await memory.DecideAsync(project,"quote",pending.Single(p=>p.Proposal.RequestId==id),id!="three",capture);
var states = MemoryService.Proposals(snapshot).Select(p=>p.State).ToHashSet();
Check(states.SetEquals(["Applied","Conflict","Rejected"]) && memory.Refresh(project,"quote").Resume.Contains("2027-01-11"),
    "approval conflict, rejection and regeneration");
TodayQueueTask LocalNow() => queue.ParseTasksFromProject(project).Single(t=>t.IsLocalOnly && t.WorkstreamId=="quote");
void ProposeDue(string request, string? dueOn = null, string? dueAt = null, bool clear = false)
{
    var targetRow = LocalNow().Row;
    var payload = new JsonObject { ["request_id"]=request,["source"]="local",["operation"]="change_due",["id"]=targetRow.Id,["version"]=targetRow.Version };
    if (dueOn != null) payload["due_on"] = dueOn;
    if (dueAt != null) payload["due_at"] = dueAt;
    if (clear) payload["clear"] = true;
    call.Invoke(null,[snapshot.Folder,"propose_task_change",payload]);
}
var at = "2027-01-15T12:00:00+09:00";
var expectedDue = DateTimeOffset.Parse(at).LocalDateTime.ToString("yyyy-MM-dd");
ProposeDue("timed", dueAt: at);
await memory.DecideAsync(project,"quote",MemoryService.Proposals(snapshot).Single(p=>p.Proposal.RequestId=="timed"),true,capture);
Check(MemoryService.Proposals(snapshot).Single(p=>p.Proposal.RequestId=="timed").State=="Applied"
    && LocalNow().Row.DueAt==at && LocalNow().Row.Due==expectedDue,"timed local due");
ProposeDue("downgrade", dueOn: "2027-01-16");
await memory.DecideAsync(project,"quote",MemoryService.Proposals(snapshot).Single(p=>p.Proposal.RequestId=="downgrade"),true,capture);
Check(MemoryService.Proposals(snapshot).Single(p=>p.Proposal.RequestId=="downgrade").State=="Failed"
    && LocalNow().Row.DueAt==at && LocalNow().Row.Due==expectedDue,"date-only downgrade refused");
ProposeDue("clear", clear: true);
await memory.DecideAsync(project,"quote",MemoryService.Proposals(snapshot).Single(p=>p.Proposal.RequestId=="clear"),true,capture);
Check(MemoryService.Proposals(snapshot).Single(p=>p.Proposal.RequestId=="clear").State=="Applied"
    && LocalNow().Row.Due=="" && LocalNow().Row.DueAt=="","clear local due");
var evidence = Path.Combine(demo,"evidence.md");
File.WriteAllText(evidence,"first");
Send("verified","Verified condition",evidence:["evidence.md"]);
memory.Refresh(project,"quote");
File.AppendAllText(evidence," changed");
var stale = memory.Refresh(project,"quote");
Check(stale.Entries.Single(e=>e.Note.RequestId=="verified").State=="Stale" && stale.Entries.Single(e=>e.Note.RequestId=="verified").Closed != null && !stale.Resume.Contains("Verified condition"), "stale evidence withheld and closed");
var edited = stale.Entries.First(e=>e.State=="Daily");
var corrected = memory.Refresh(project,"quote",selected:edited,action:"Correct",correction:"Corrected entry");
var promoted = memory.Refresh(project,"quote",selected:corrected.Entries.First(e=>e.Note.RequestId==edited.Note.RequestId),action:"Lesson");
Check(promoted.Resume.Contains("Corrected entry") && !promoted.Resume.Contains(edited.Text),"correction and history");
Send("rejected","Rejected item");
var rejected = memory.Refresh(project,"quote");
memory.Refresh(project,"quote",selected:rejected.Entries.Single(e=>e.Note.RequestId=="rejected"),action:"Reject");
Send("rejected-again","Rejected item");
var afterReject = memory.Refresh(project,"quote");
Check(afterReject.Entries.Count==rejected.Entries.Count && !afterReject.Entries.Any(e=>e.Note.RequestId=="rejected-again")
    && afterReject.Entries.Single(e=>e.Note.RequestId=="rejected").State=="Rejected","duplicate after rejected memory");
var approvedEvidence = Path.Combine(demo,"approved-evidence.md");
File.WriteAllText(approvedEvidence,"one");
Send("approved-stale","Approved stale condition",evidence:["approved-evidence.md"]);
var approvedEntry = memory.Refresh(project,"quote").Entries.Single(e=>e.Note.RequestId=="approved-stale");
memory.Refresh(project,"quote",selected:approvedEntry,action:"Fact");
File.AppendAllText(approvedEvidence," two");
var staleApproved = memory.Refresh(project,"quote");
Send("approved-refreshed","Approved stale condition",evidence:["approved-evidence.md"]);
var refreshedApproved = memory.Refresh(project,"quote");
Check(staleApproved.Entries.Single(e=>e.Note.RequestId=="approved-stale").State=="Stale"
    && refreshedApproved.Entries.Single(e=>e.Note.RequestId=="approved-refreshed").State=="Daily",
    "a record submitted again after its evidence changed is accepted");
Send("overlap-live","Overlaps a live record",evidence:["approved-evidence.md"]);
var overlapLive = memory.Refresh(project,"quote");
Check(overlapLive.Entries.Single(e=>e.Note.RequestId=="overlap-live").State=="Review", "overlap with a live record still needs review");
foreach (var closing in new[] { "overlap-live", "approved-refreshed" })
    overlapLive = memory.Refresh(project,"quote",selected:overlapLive.Entries.Single(e=>e.Note.RequestId==closing),action:"Reject");
Send("overlap-closed","Overlaps closed records only",evidence:["approved-evidence.md"]);
Check(memory.Refresh(project,"quote").Entries.Single(e=>e.Note.RequestId=="overlap-closed").State=="Daily", "overlap with closed records is not a conflict");
var catalog = new MemoryCatalogService(paths,encoding);
var docs = await catalog.ReadAsync(project,"quote",promoted,default);
Check(docs.Any(f=>f.Kind=="Preview" && f.Body==promoted.Resume) && docs.Any(f=>f.Kind=="Daily") && docs.Any(f=>f.Kind=="Focus"),"catalog and shared preview");
memory.Refresh(project,"quote",new MemoryOptions(demo,true,false,false,true,true));
Send("backdated","Backdated handoff");
File.SetLastWriteTimeUtc(Path.Combine(intake,"backdated.json"),DateTime.UtcNow.AddMinutes(-5));
var restoredIntake = memory.Refresh(project,"quote",new MemoryOptions(demo,true,true,false,true,true));
Check(!restoredIntake.Entries.Any(e=>e.Note.RequestId=="backdated") && !restoredIntake.Resume.Contains("Backdated handoff"),
    "backdated intake skipped after re-enable");
MemorySnapshot Submit(MemoryEvent entry)
{
    File.WriteAllText(Path.Combine(intake,entry.RequestId+".json"),JsonSerializer.Serialize(entry,json));
    return memory.Refresh(project,"quote");
}
var start = new MemoryEvent(1,"step1","handoff","claude_code",new("Demo","quote"),"Implemented date change",
    "reported",[],"Check reload",new("asana","12345"));
var firstStep = Submit(start);
var probe = Submit(start with { RequestId="probe-123", Summary="Curia connection test", Task=null, Next=null });
Check(probe.LastProbe?.StartsWith("probe-123 · claude_code") == true && firstStep.Resume==probe.Resume &&
    probe.Entries.Count==firstStep.Entries.Count,"connection probe stays out of memory");
var progress = start with { RequestId="step2", Source="copilot_cli", FollowUp="step1", ExpectedVersion=1,
    Summary="Reload succeeded", Next="Check timezone" };
var secondStep = Submit(progress);
Check(secondStep.Entries.Last().State=="Daily" && secondStep.Resume.Contains("Check timezone") &&
    !secondStep.Resume.Contains("Check reload"),"automatic linked progress replaces old next");
var verified = progress with { RequestId="step3", FollowUp="step2", Verification="verified",
    Summary="Timezone passed", Next=null, Evidence=["evidence.md"] };
var resolved = Submit(verified);
Check(resolved.Entries.Last().State=="Daily" && resolved.Resume.Contains("Timezone passed") &&
    !resolved.Resume.Contains("Check timezone") && !resolved.Resume.Contains("Check reload"),"verified check resolves next");
Check(Submit(progress with { RequestId="race", Summary="Concurrent update" }).Entries.Last().State=="Review",
    "competing follow-up held");
Check(Submit(progress with { RequestId="different", FollowUp="step3", Task=new("local",first.Row.Id) }).Entries.Last().State=="Review",
    "unrelated follow-up held");
var taskPath = paths.Tasks(project,"quote");
var oldTasks = File.ReadAllBytes(taskPath);
File.WriteAllText(taskPath, string.Join("\n",Enumerable.Range(1,9).Select(i=>row.Replace("12345","9999"+i)))+
    "\n"+row.Replace("[ ]","[x]"));
var compact = memory.Refresh(project,"quote");
Check(compact.Resume.Split('\n').Count(l=>l.StartsWith("asana "))==6 && !compact.Resume.Contains("Timezone passed") &&
    !compact.Resume.Contains("asana 12345 ") && compact.Resume.Contains("Partial list"),"bounded open tasks exclude completed handoffs");
Check(((string)call.Invoke(null,[snapshot.Folder,"list_tasks",new JsonObject()])!).Contains("asana 99999 "),
    "MCP lookup retains omitted tasks");
File.WriteAllBytes(taskPath,oldTasks);
var manual = Path.Combine(snapshot.Folder,"MEMORY.md");
File.WriteAllText(manual,"manual change");
try { memory.Refresh(project,"quote"); throw new Exception("Manual change lost."); }
catch(IOException) { Check(File.ReadAllText(manual)=="manual change","manual edits protected"); }
// No live credentials or network requests. The handler rejects any unexpected method.
Environment.SetEnvironmentVariable("ASANA_TOKEN", "test-only");
config.SaveAsanaProjectConfig(project,new AsanaProjectConfig { AsanaProjectGids=["77"], WorkstreamProjectMap = new() { ["77"]="quote" } });
var fake = new FakeAsana();
using var client = new HttpClient(fake);
var api = new TaskCommandService(discovery,queue,encoding,config,paths,client);
var remote = queue.ParseTasksFromProject(project).Single(t=>t.Row.Id=="12345");
fake.LiveDate = "2027-01-04";
Check(!(await api.ApplyAsync(remote,"change_due","2027-01-11")).Success && fake.Writes==0,"external edit stops Asana write");
fake.LiveDate = "2027-01-08";
fake.AfterWrite = () => File.AppendAllText(path,"external note\n", Encoding.Unicode);
var timed = await api.ApplyAsync(remote,"change_due","2027-01-11");
Check(timed.Success && fake.Writes==1 && fake.OnlyDue && File.ReadAllText(path).Contains("external note"),"Asana minimal update, preserve unrelated edit " + timed.Message);
var updatedRemote = queue.ParseTasksFromProject(project).Single(t=>t.Row.Id=="12345");
fake.AfterWrite = () => File.WriteAllText(path,File.ReadAllText(path).Replace("見積を確認","Edited outside"),Encoding.Unicode);
var pendingSync = await api.ApplyAsync(updatedRemote,"change_due","2027-01-12");
Check(pendingSync.Success && pendingSync.Change==null && fake.Writes==2 && pendingSync.Message.Contains("pending"),"Asana accepted, local conflict sync pending");
var fakeCapture = new CaptureService(new LlmClientService(config),config,encoding,discovery,api,paths,client);
var preview = new AsanaTaskCreatePreview { TaskName="test creation", ProjectGid="77" };
await fakeCapture.CreateAsanaTaskAsync(preview,"first");
await fakeCapture.CreateAsanaTaskAsync(preview,"second");
Check(fake.Posts==1,"creation timeout prevents duplicate POST");
var gitExcludeFixture = Path.Combine(root, "git-exclude-fixture");
var gitExcludeHelper = typeof(MemoryService).Assembly.GetType("Curia.Services.GitExcludeHelper")!;
var addPatternsMethod = gitExcludeHelper.GetMethod("AddPatterns", BindingFlags.Public | BindingFlags.Static)!;
var hasAllPatternsMethod = gitExcludeHelper.GetMethod("HasAllPatterns", BindingFlags.Public | BindingFlags.Static)!;
var removePatternsMethod = gitExcludeHelper.GetMethod("RemovePatterns", BindingFlags.Public | BindingFlags.Static)!;
var tryFindMethod = gitExcludeHelper.GetMethod("TryFind", BindingFlags.Public | BindingFlags.Static)!;
void AddExcludes(string exclude, string header, params string[] patterns) =>
    addPatternsMethod.Invoke(null, new object?[] { exclude, header, patterns });
bool HasAllExcludes(string exclude, params string[] patterns) =>
    (bool)hasAllPatternsMethod.Invoke(null, new object?[] { exclude, patterns })!;
void RemoveExcludes(string exclude, string header, params string[] patterns) =>
    removePatternsMethod.Invoke(null, new object?[] { exclude, header, patterns });
object? FindGitExclude(string target, string? bound) =>
    tryFindMethod.Invoke(null, new object?[] { target, bound });
var addExcludeDir = Path.Combine(gitExcludeFixture, "add-repo", ".git", "info");
Directory.CreateDirectory(addExcludeDir);
var addExclude = Path.Combine(addExcludeDir, "exclude");
File.WriteAllText(addExclude, "# user\n/user-keep.txt\n");
AddExcludes(addExclude, "# Curia Agent Hub", "/App/File.md", "/app/Dir/");
var addedExclude = File.ReadAllText(addExclude);
Check(addedExclude.Contains("# user\n/user-keep.txt") &&
    addedExclude.Contains("# Curia Agent Hub\n/App/File.md\n/app/Dir/") &&
    HasAllExcludes(addExclude, "/app/file.md", "/APP/DIR/"), "git exclude add and case-insensitive match");
var addedLineCount = File.ReadAllLines(addExclude).Length;
AddExcludes(addExclude, "# Curia Agent Hub", "/app/file.md", "/APP/dir/");
Check(File.ReadAllLines(addExclude).Length == addedLineCount, "git exclude add deduplicated case-insensitively");
var removeExclude = Path.Combine(addExcludeDir, "exclude-remove");
File.WriteAllText(removeExclude,
    "# user top\n/user-top.txt\n\n# Curia Agent Hub\n/App/File.md\n/app/Dir/\n\n# Other section\n/app/File.md\n/other-keep.txt\n");
RemoveExcludes(removeExclude, "# Curia Agent Hub", "/app/file.md");
Check(File.ReadAllText(removeExclude) ==
    "# user top\n/user-top.txt\n\n# Curia Agent Hub\n/app/Dir/\n\n# Other section\n/app/File.md\n/other-keep.txt\n",
    "git exclude remove scoped to section preserves user lines and other sections");
RemoveExcludes(removeExclude, "# Curia Agent Hub", "/APP/DIR/");
Check(File.ReadAllText(removeExclude) ==
    "# user top\n/user-top.txt\n\n# Other section\n/app/File.md\n/other-keep.txt\n",
    "git exclude empty section header removed without duplicate blanks");
var tailExclude = Path.Combine(addExcludeDir, "exclude-tail");
File.WriteAllText(tailExclude, "# user\n/user-keep.txt\n\n# Curia Agent Hub\n/only/\n");
RemoveExcludes(tailExclude, "# Curia Agent Hub", "/ONLY/");
Check(File.ReadAllText(tailExclude) == "# user\n/user-keep.txt\n", "git exclude empty trailing section cleanup");
var leadingExclude = Path.Combine(addExcludeDir, "exclude-leading");
File.WriteAllText(leadingExclude, "# Curia Agent Hub\n/only/\n\n# Other section\n/other-keep.txt\n");
RemoveExcludes(leadingExclude, "# Curia Agent Hub", "/ONLY/");
Check(File.ReadAllText(leadingExclude) == "# Other section\n/other-keep.txt\n", "git exclude empty leading section cleanup");
var boundOuter = Path.Combine(gitExcludeFixture, "bound-outer");
var boundProject = Path.Combine(boundOuter, "project");
var boundTarget = Path.Combine(boundProject, "sub");
Directory.CreateDirectory(Path.Combine(boundOuter, ".git", "info"));
Directory.CreateDirectory(boundTarget);
Check(FindGitExclude(boundTarget, boundProject) == null && FindGitExclude(boundTarget, null) != null,
    "git exclude boundRoot stops search above project");
var gitInstallRoot = Path.Combine(root, "git-install-repo");
Directory.CreateDirectory(Path.Combine(gitInstallRoot, ".git", "info"));
var gitInstallExclude = Path.Combine(gitInstallRoot, ".git", "info", "exclude");
File.WriteAllText(gitInstallExclude, "# user\n/user-keep.txt\n");
var gitInstallProject = new ProjectInfo
{
    Name = "GitDemo", Path = gitInstallRoot,
    AiContextPath = Path.Combine(gitInstallRoot, "_ai-context"),
    AiContextContentPath = Path.Combine(gitInstallRoot, "_ai-context", "context")
};
var gitInstallSnapshot = memory.Refresh(gitInstallProject, "",
    new MemoryOptions(gitInstallRoot, true, true, false, true, true));
var gitInstallCheck = MemoryService.Install(gitInstallProject, "", gitInstallSnapshot, hub, checkOnly: true);
Check(gitInstallCheck.Contains("Missing") &&
    !File.Exists(Path.Combine(gitInstallRoot, "CLAUDE.local.md")) &&
    !File.ReadAllText(gitInstallExclude).Contains("Curia local collaboration"),
    "non-managed Git checkOnly leaves files and exclude unchanged");
var gitInstallMessage = MemoryService.Install(gitInstallProject, "", gitInstallSnapshot, hub);
var gitAgentsRule = Path.Combine(gitInstallRoot, ".agents/rules/curia.local.md");
Check(gitInstallMessage.Contains("excluded") &&
    File.Exists(Path.Combine(gitInstallRoot, "CLAUDE.local.md")) &&
    File.Exists(Path.Combine(gitInstallRoot, ".github/instructions/curia.local.instructions.md")) &&
    File.Exists(Path.Combine(gitInstallRoot, "AGENTS.override.md")) &&
    File.Exists(gitAgentsRule) && File.ReadAllText(gitAgentsRule).StartsWith("---\ntrigger: always_on\n---") &&
    File.Exists(Path.Combine(gitInstallRoot, ".claude/skills/curia-resume/SKILL.md")) &&
    File.Exists(Path.Combine(gitInstallRoot, ".claude/skills/curia-remember/SKILL.md")) &&
    File.Exists(Path.Combine(gitInstallRoot, ".agents/skills/curia-resume/SKILL.md")) &&
    File.Exists(Path.Combine(gitInstallRoot, ".agents/skills/curia-remember/SKILL.md")) &&
    File.Exists(Path.Combine(gitInstallRoot, ".claude/skills/curia-task/SKILL.md")) &&
    File.Exists(Path.Combine(gitInstallRoot, ".agents/skills/curia-task/SKILL.md")) &&
    !File.Exists(Path.Combine(gitInstallRoot, "CLAUDE.md")) &&
    !File.Exists(Path.Combine(gitInstallRoot, "AGENTS.md")) &&
    File.ReadAllText(gitInstallExclude).StartsWith("# user\n/user-keep.txt") &&
    HasAllExcludes(gitInstallExclude,
        "/claude.local.md", "/.github/instructions/curia.local.instructions.md",
        "/agents.override.md", "/.agents/rules/curia.local.md",
        "/.claude/skills/curia-resume/", "/.claude/skills/curia-remember/",
        "/.agents/skills/curia-resume/", "/.agents/skills/curia-remember/",
        "/.claude/skills/curia-task/", "/.agents/skills/curia-task/"),
    "non-managed Git install writes local files and excludes them");
Check(MemoryService.Install(gitInstallProject, "", gitInstallSnapshot, hub, checkOnly: true).Contains("passed"),
    "non-managed Git checkOnly passes after install");
var gitIntake = Path.Combine(memory.Folder(gitInstallProject, ""), "bridge/intake");
Directory.CreateDirectory(gitIntake);
File.WriteAllText(Path.Combine(gitIntake, "antigravity-handoff.json"),
    JsonSerializer.Serialize(new MemoryEvent(1, "antigravity-handoff", "handoff", "antigravity",
        new("GitDemo", ""), "Antigravity handoff accepted", "reported", []), json));
File.WriteAllText(Path.Combine(gitIntake, "codex-handoff.json"),
    JsonSerializer.Serialize(new MemoryEvent(1, "codex-handoff", "handoff", "codex_cli",
        new("GitDemo", ""), "Codex handoff accepted", "reported", []), json));
var gitSourceSnapshot = memory.Refresh(gitInstallProject, "");
Check(gitSourceSnapshot.Entries.Any(e => e.Note.RequestId == "antigravity-handoff" && e.Note.Source == "antigravity")
    && gitSourceSnapshot.Entries.Any(e => e.Note.RequestId == "codex-handoff" && e.Note.Source == "codex_cli"),
    "antigravity and codex_cli handoffs accepted");
var setup = new ContextCompressionLayerService(config);
var created = await discovery.SetupProjectAsync("Managed","full","project",[]);
var ccl = await setup.SetupForProjectAsync("Managed","full","project");
Check(created.Success && ccl.Success,"new project and context setup " + ccl.Message);
var managed = (await discovery.GetProjectInfoListAsync(force:true)).Single(p=>p.Name=="Managed");
var managedCloud = Path.Combine(root,"cloud","Managed");
var agentPath = Path.Combine(managed.Path,"AGENTS.md");
var claudePath = Path.Combine(managed.Path,"CLAUDE.md");
Check(File.ReadAllText(agentPath).Contains("curia.local.md") && !Directory.Exists(memory.Folder(managed,"")) &&
    new DirectoryInfo(Path.Combine(managed.Path,".github")).LinkTarget!=null,"sharing defaults off and CLI junction created" + (Directory.Exists(Path.Combine(managed.Path,".github")) ? "" : string.Join("\n", ccl.Logs)));
var connection = memory.Refresh(managed,"", new MemoryOptions(managed.Path,true,true,false,true,true,true));
MemoryService.Install(managed,"",connection,hub);
Check(File.ReadAllText(Path.Combine(managed.Path,"_ai-context/curia.local.md")).Contains(connection.Folder)
    && File.ReadAllText(Path.Combine(managedCloud,".github/copilot-instructions.md")).Contains("curia.local.md")
    && !Directory.GetFiles(managedCloud,"*.md",SearchOption.AllDirectories).Any(f=>File.ReadAllText(f).Contains(config.ConfigDir)),
    "shared CLI skills and private mapping");
File.WriteAllText(agentPath, "My agents");
File.WriteAllText(claudePath, "My rules");
var custom = Path.Combine(managedCloud,".claude/skills/custom/SKILL.md");
Directory.CreateDirectory(Path.GetDirectoryName(custom)!);
File.WriteAllText(custom,"Custom");
await discovery.SetupProjectAsync("Managed","full","project",[]);
var rerun = await setup.SetupForProjectAsync("Managed","full","project");
Check(rerun.Success && File.ReadAllText(agentPath)=="My agents" && File.ReadAllText(claudePath)=="My rules" &&
    File.ReadAllText(custom)=="Custom" && File.Exists(Path.Combine(managedCloud,".claude/skills/curia-resume/SKILL.md")),
    "repeat setup preserves instructions, custom and collaboration skills");
string CallText(string name, JsonObject callArgs) => (string)call.Invoke(null,[connection.Folder,name,callArgs])!;
string State(string text) => JsonNode.Parse(text)!["State"]!.ToString();
var note = new MemoryEvent(1,"mcp-note","handoff","claude_code",new("Managed",""),"MCP handoff note","reported",[]);
var hargs = new JsonObject { ["handoff"] = JsonSerializer.SerializeToNode(note, json) };
var pendingHandoff = CallText("propose_handoff", hargs);
var duplicateHandoff = CallText("propose_handoff", hargs);
Check(State(pendingHandoff)=="Pending" && State(duplicateHandoff)=="Pending"
    && Directory.GetFiles(Path.Combine(connection.Folder,"mcp-intake"),"*.json").Length==1,"propose_handoff MCP-only deduplicated");
bool scopeRefused = false;
var wrongNote = new MemoryEvent(1,"mcp-wrong","handoff","claude_code",new("Managed","other"),"Wrong scope","reported",[]);
try { CallText("propose_handoff", new JsonObject { ["handoff"] = JsonSerializer.SerializeToNode(wrongNote, json) }); }
catch(TargetInvocationException) { scopeRefused = true; }
Check(scopeRefused && !File.Exists(Path.Combine(connection.Folder,"mcp-intake/mcp-wrong.json")),"propose_handoff wrong scope refused");
var afterHandoff = memory.Refresh(managed,"");
Check(afterHandoff.Entries.Single(e=>e.Note.RequestId=="mcp-note").State=="Daily"
    && State(CallText("get_proposal_status", new JsonObject { ["request_id"]="mcp-note" }))=="Daily"
    && State(CallText("propose_handoff", hargs))=="Daily","handoff status after refresh");
var pendingTask = CallText("propose_task_change", new JsonObject {
    ["request_id"]="managed-pending",["operation"]="create",["source"]="local",["id"]="",["version"]="",["title"]="Managed pending task" });
Check(State(pendingTask)=="Pending","MCP task proposal pending");
var poller = Create();
var refreshed = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
poller.Refreshed += () => { refreshed.TrySetResult(true); };
poller.Start();
await refreshed.Task.WaitAsync(TimeSpan.FromSeconds(15));
Check(!config.LoadSettings().AiEnabled
    && poller.Highlights.Any(h=>h.Project.Name=="Managed" && h.Stream=="" && h.Text.Contains("MCP handoff note"))
    && poller.Highlights.Any(h=>h.Project.Name=="Managed" && h.Review && h.Text.Contains("Needs review")),"polling Highlights with disabled AI");
var received = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
poller.Refreshed += () =>
{
    if (poller.Highlights.Any(h => h.Project.Name == "Managed" && h.Text.Contains("Immediate next step")))
        received.TrySetResult(true);
};
var nextNote = note with { RequestId = "wake-test", Summary = "Immediate next step" };
CallText("propose_handoff", new JsonObject { ["handoff"] = JsonSerializer.SerializeToNode(nextNote, json) });
await received.Task.WaitAsync(TimeSpan.FromSeconds(10));
Check(File.ReadAllText(Path.Combine(connection.Folder,"bridge/focus.generated.md")).Contains("Immediate next step"),
    "new intake wakes background resume before 30-second poll");
poller.Dispose();
memory.Disconnect(managed,"");
Check(!memory.Refresh(managed,"").Options.Enabled && File.ReadAllText(Path.Combine(connection.Folder,"bridge/focus.generated.md"))=="Connection disabled.","disconnection clears resume");
Check(MemoryService.Proposals(connection).Single(p=>p.Proposal.RequestId=="managed-pending").State=="Expired","disconnect expires pending task proposal");
Exception? uiError = null;
var thread = new Thread(() =>
{
    try
    {
        var app = new Curia.App();
        app.InitializeComponent();
        var vm = new Curia.ViewModels.MemoryViewModel(discovery,memory,catalog,hub,config,capture);
        var setupPage = new Curia.Views.Pages.SetupPage(new Curia.ViewModels.SetupViewModel(discovery,setup,memory));
        setupPage.Measure(new System.Windows.Size(1000,680));
        var page = new Curia.Views.Pages.MemoryPage(vm,memory);
        page.Measure(new System.Windows.Size(1000,680));
        page.Arrange(new System.Windows.Rect(0,0,1000,680));
    }
    catch(Exception ex) { uiError = ex; }
});
thread.SetApartmentState(ApartmentState.STA);
thread.Start();
thread.Join();
if (uiError != null) throw uiError;
Check(true,"WPF memory page loaded and arranged");

sealed class FakeAsana : HttpMessageHandler
{
    public string LiveDate = "";
    public int Writes, Posts;
    public bool OnlyDue;
    public Action? AfterWrite;
    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        if (request.Method == HttpMethod.Post) { Posts++; throw new TaskCanceledException("Fixture timeout"); }
        if (request.Method == HttpMethod.Put)
        {
            Writes++;
            var fields = JsonNode.Parse(await request.Content!.ReadAsStringAsync(cancellationToken))!["data"]!.AsObject();
            OnlyDue = fields.Count == 1 && fields.ContainsKey("due_on");
            LiveDate = fields["due_on"]!.ToString();
            AfterWrite?.Invoke();
        }
        else if (request.Method != HttpMethod.Get) throw new Exception("Unexpected method");
        return new HttpResponseMessage(System.Net.HttpStatusCode.OK)
        {
            Content = new StringContent(JsonSerializer.Serialize(new { data = new {
                due_on = LiveDate, due_at = (string?)null, completed = false, modified_at="test",
                projects = new[] { new { gid = "77" } }
            }}))
        };
    }
}

