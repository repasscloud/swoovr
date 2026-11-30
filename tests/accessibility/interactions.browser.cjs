// Actual Edge keyboard/media/text-resize/rendered-theme/staff floor. No screen-reader certification.
const assert=require('node:assert/strict'),fs=require('node:fs/promises'),path=require('node:path');
const {chromium}=require(process.env.SWOOVR_PLAYWRIGHT_PATH||'playwright');
const {managedEdge}=require('../auth/managed-edge.cjs');
const {web,admin,createStaff,staffToken,rootAdminToken,fillStaffOtp,call,createMember,memberToken,cli,matchReady,sql,claims}=require('../auth/local-tokens.cjs');
const crypto=require('node:crypto');
const palettes=require('../../src/Swoovr.Web/wwwroot/appearance-palettes.js'),audit=require('./audit.cjs'),{synthetic}=require('../media/synthetic-images.cjs');
if(!process.env.SWOOVR_TEST_APP_DATABASE)throw Error('Use owned runner.');
// D502: open a dialog with the keyboard in mind. Focus moves inside, Tab and Shift+Tab stay inside, Escape closes it (where
// allowed) and focus comes back to the control that opened it.
async function keyboardDialog(page,check,{root,label,opener,escape=true}){
 const inside=()=>page.evaluate(r=>{const e=document.querySelector(r),a=document.activeElement;return !!e&&!!a&&e.contains(a)&&a!==document.body;},root);
 const moved=await page.waitForFunction(r=>{const e=document.querySelector(r),a=document.activeElement;return !!e&&e.contains(a)&&a!==e;},root,{timeout:10000}).then(()=>true,()=>false);
 check(moved,`${label}: focus moves into the dialog when it opens`);
 const count=await page.evaluate(r=>document.querySelector(r)?.querySelectorAll('a[href],button,input,select,textarea,[tabindex]').length??0,root);
 let kept=true;for(let i=0;i<count+2;i++){await page.keyboard.press('Tab');if(!await inside())kept=false;}
 check(kept,`${label}: Tab stays inside the dialog`);
 kept=true;for(let i=0;i<count+2;i++){await page.keyboard.press('Shift+Tab');if(!await inside())kept=false;}
 check(kept,`${label}: Shift+Tab stays inside the dialog`);
 await page.keyboard.press('Escape');
 if(!escape){await page.waitForTimeout(600);check(await page.locator(root).count()===1&&await inside(),`${label}: Escape doesn't dismiss a prompt the member must answer`);return;}
 const closed=await page.waitForSelector(root,{state:'detached',timeout:10000}).then(()=>true,()=>false);check(closed,`${label}: Escape closes it`);
 const back=await page.waitForFunction(o=>document.activeElement===document.querySelector(o),opener,{timeout:5000}).then(()=>true,()=>false);
 check(back,`${label}: focus returns to ${opener}`);
}

async function dialogs(edge,check){
 const [me,other]=await Promise.all(['a11y-dialogs','a11y-dialogs-other'].map(createMember));
 await cli('beta','add',me.email,other.email);
 const a=await memberToken(edge.browser,me),b=await memberToken(edge.browser,other),pid={};
 for(const [token,name,key] of [[a,'Fictional Dialog Member','me'],[b,'Fictional Dialog Other','other']]){
  const saved=await call(token,'/api/me/profile',{method:'PUT',body:{displayName:name,homeCityId:2078025}});assert.equal(saved.status,200);pid[key]=saved.body.publicId;
  await call(token,'/api/me/modes/friends',{method:'PUT',body:{enabled:true,visible:true}});await matchReady(token);
 }
 const account=await sql(`SELECT id FROM accounts WHERE subject='${claims(a).sub}'`);
 const context=await edge.browser.newContext({viewport:{width:1280,height:900}});
 try{
  const page=await context.newPage();
  // Two approved fictional photos in the library (owned local media), so the picker, viewer and delete have something.
  await page.goto(web+'/privacy');
  const jpeg=await synthetic(page,{kind:'gradient',type:'image/jpeg',seed:502}),hash=crypto.createHash('sha256').update(jpeg).digest('hex');
  await fs.mkdir(path.join(process.env.Media__Local__Path,'photos'),{recursive:true});
  for(const media of [crypto.randomUUID(),crypto.randomUUID()]){
   await fs.writeFile(path.join(process.env.Media__Local__Path,'photos',media.replaceAll('-','')),jpeg,{mode:0o600});
   await sql(`INSERT INTO media_items(id,account_id,status,object_key,sha256,upload_sha256,content_type,width,height,bytes,created_at,screen_attempts,known_content_checked,screener,screened_at) VALUES('${media}','${account}','Passed','photos/${media.replaceAll('-','')}',decode('${hash}','hex'),decode('${hash}','hex'),'image/jpeg',640,480,${jpeg.length},now()-interval '2 hours',1,false,'synthetic-fixture',now())`);
  }
  await page.goto(web+'/account/sign-in?intro=done');await page.fill('#username',me.email);await page.fill('#password',me.password);
  await Promise.all([page.waitForURL(web+'/explore'),page.click('#kc-login')]);
  await page.goto(web+'/me/photos');await page.waitForSelector('[data-photos-panel=ready]');
  // The mode picker (PhotoPicker): its button fetches fresh links first, then opens it.
  await page.focus('[data-add-mode-photos]');await page.keyboard.press('Enter');await page.waitForSelector('[data-photo-picker]');
  await keyboardDialog(page,check,{root:'.ph-overlay',label:'photo picker',opener:'[data-add-mode-photos]'});
  // The photo viewer, from a library tile.
  await page.locator('button.ph-open[aria-label^="Open photo"]').first().evaluate(e=>e.setAttribute('data-a11y-opener',''));
  await page.focus('[data-a11y-opener]');await page.keyboard.press('Enter');await page.waitForSelector('[data-photo-viewer]');
  check(await page.waitForFunction(()=>document.activeElement?.id==='ph-viewer-title',null,{timeout:5000}).then(()=>true,()=>false),'photo viewer: focus moves to its title');
  await keyboardDialog(page,check,{root:'[data-photo-viewer]',label:'photo viewer',opener:'[data-a11y-opener]'});
  // Delete this photo? from the library's Delete.
  const del=await page.locator('[data-delete-photo]').first().getAttribute('data-delete-photo');
  await page.focus(`[data-delete-photo="${del}"]`);await page.keyboard.press('Enter');await page.waitForSelector(`[data-confirm-delete-photo="${del}"]`);
  await keyboardDialog(page,check,{root:'.ph-overlay',label:'delete photo',opener:`[data-delete-photo="${del}"]`});
  // New private album: focus goes to its name.
  await page.focus('[data-new-album]');await page.keyboard.press('Enter');await page.waitForSelector('[data-new-album-form]');
  check(await page.waitForFunction(()=>document.activeElement?.matches('[data-album-name]'),null,{timeout:5000}).then(()=>true,()=>false),'new album: focus moves to the name');
  await keyboardDialog(page,check,{root:'.ph-overlay',label:'new album',opener:'[data-new-album]'});
  await page.focus('[data-new-album]');await page.keyboard.press('Enter');await page.waitForSelector('[data-album-name]');
  await page.fill('[data-album-name]','Fictional weekend');
  await Promise.all([page.waitForURL(/\/me\/photos\/albums\//),page.click('[data-create-album]')]);
  await page.waitForSelector('[data-delete-album]');
  // The album's picker and Delete album?.
  await page.waitForSelector('[data-album-from-library]:not([disabled])');
  await page.focus('[data-album-from-library]');await page.keyboard.press('Enter');await page.waitForSelector('[data-photo-picker]');
  await keyboardDialog(page,check,{root:'.ph-overlay',label:'album picker',opener:'[data-album-from-library]'});
  await page.focus('[data-delete-album]');await page.keyboard.press('Enter');await page.waitForSelector('[data-confirm-delete-album]');
  await keyboardDialog(page,check,{root:'.ph-overlay',label:'delete album',opener:'[data-delete-album]'});
  // The correction prompts (D166, D429) can't be dismissed: focus is inside, Tab stays inside, Escape changes nothing.
  const dob=await sql(`SELECT dob_check FROM member_profiles WHERE account_id='${account}'`),name=await sql(`SELECT name_check FROM member_profiles WHERE account_id='${account}'`);
  await sql(`UPDATE member_profiles SET dob_check='CorrectionNeeded' WHERE account_id='${account}'`);
  await page.goto(web+'/me/verification');await page.waitForSelector('[data-dob-correction=open]',{timeout:20000});
  check(await page.waitForFunction(()=>document.activeElement?.id==='dob-correction-heading',null,{timeout:5000}).then(()=>true,()=>false),'date of birth prompt: focus moves to its heading');
  await keyboardDialog(page,check,{root:'[data-dob-correction=open]',label:'date of birth prompt',escape:false});
  await sql(`UPDATE member_profiles SET dob_check=${dob?`'${dob}'`:'NULL'}, name_check='CorrectionNeeded' WHERE account_id='${account}'`);
  await page.goto(web+'/me/verification');await page.waitForSelector('[data-name-correction=open]',{timeout:20000});
  await page.waitForFunction(()=>!document.querySelector('[data-name-correction=open] [role=status]')?.textContent.includes('Loading'),null,{timeout:20000}).catch(()=>{});
  await keyboardDialog(page,check,{root:'[data-name-correction=open]',label:'name prompt',escape:false});
  await sql(`UPDATE member_profiles SET name_check=${name?`'${name}'`:'NULL'} WHERE account_id='${account}'`);
  // D502: the "report received" note is grouped under Safety, not Your account.
  const ask=await call(b,'/api/requests',{method:'POST',body:{to:pid.me,mode:'friends'}});assert.equal(ask.status,201);
  assert.equal((await call(a,`/api/requests/${ask.body.id}/accept`,{method:'POST'})).status,200);
  const chat=(await call(b,'/api/conversations',{method:'POST',body:{to:pid.me,mode:'friends'}})).body.id;
  assert.equal((await call(b,`/api/conversations/${chat}/messages`,{method:'POST',body:{text:'Fictional message to report'}})).status,201);
  assert.equal((await call(a,'/api/reports',{method:'POST',body:{subjectType:'conversation',subjectId:chat,category:'spam',block:false}})).status,201);
  await page.goto(web+'/me/notifications');await page.waitForSelector('[data-notification-kind=reportReceived]',{timeout:20000});
  check((await page.locator('[data-notification-kind=reportReceived] .rd-note-text > .field-help').first().innerText()).startsWith('Safety ·'),'report received is grouped under Safety');
 }finally{await context.close();}
}

(async()=>{const edge=await managedEdge(chromium),contexts=[],failures=[];let checks=0;
const check=(ok,label)=>{checks++;if(!ok)failures.push(label);};
try{
 const context=await edge.browser.newContext({viewport:{width:390,height:844}});contexts.push(context);const page=await context.newPage();
 await page.goto(web+'/privacy');await page.waitForSelector('main h1');await page.waitForLoadState('networkidle');await page.locator('.skip-link').focus();
 check(await page.locator('.skip-link').evaluate(e=>{const r=e.getBoundingClientRect();return document.activeElement===e&&r.top>=0&&r.bottom<=innerHeight;}),'member skip link visible when focused');
 await page.keyboard.press('Enter');await page.waitForTimeout(300);check(await page.evaluate(()=>document.activeElement?.id==='main-content'&&location.pathname==='/privacy'),'member skip link moves actual focus to same-page main');
 for(const palette of palettes)for(const mode of ['light','dark']){
  await page.evaluate(({scheme,mode})=>{document.documentElement.dataset.scheme=scheme;document.documentElement.dataset.theme=mode;},{scheme:palette.id,mode});
  const problems=await page.evaluate(audit);check(!problems.length,`rendered ${palette.id}/${mode}: ${problems.join('; ')}`);
 }
 await page.evaluate(()=>{document.documentElement.dataset.scheme='standard';document.documentElement.dataset.theme='light';document.documentElement.style.fontSize='200%';});
 await page.setViewportSize({width:320,height:844});const reflow=await page.evaluate(()=>({ok:document.documentElement.scrollWidth<=innerWidth+1,width:document.documentElement.scrollWidth,widest:[...document.querySelectorAll('body *')].filter(e=>e.getBoundingClientRect().right>innerWidth+1).slice(-3).map(e=>e.tagName.toLowerCase()+(e.className&&typeof e.className==='string'?'.'+e.className.trim().split(/\s+/).join('.'):'')+':'+Math.round(e.getBoundingClientRect().right)).join(', ')}));
 check(reflow.ok,`member text resized200% at320px reflows (page ${reflow.width}px; past the edge: ${reflow.widest})`);
 await page.evaluate(()=>document.documentElement.style.fontSize='');
 await page.emulateMedia({reducedMotion:'reduce',forcedColors:'active'});
 check(await page.evaluate(()=>matchMedia('(prefers-reduced-motion: reduce)').matches&&matchMedia('(forced-colors: active)').matches),'actual reduced-motion/forced-colors media active');
 check(await page.evaluate(()=>{const e=document.createElement('span');e.style.cssText='animation-duration:2s;transition-duration:2s';document.body.append(e);const s=getComputedStyle(e),ok=parseFloat(s.animationDuration)<=0.001&&parseFloat(s.transitionDuration)<=0.001;e.remove();return ok;}),'global reduced-motion duration override');
 await page.locator('.skip-link').focus();check(await page.locator('.skip-link').evaluate(e=>getComputedStyle(e).outlineStyle!=='none'),'member focus outline survives forced colors');
 await page.emulateMedia({reducedMotion:'no-preference',forcedColors:'none'});
 await dialogs(edge,check);
 const root=await rootAdminToken(edge.browser),staff=await createStaff('a11y-admin');
 assert.equal((await call(root,'/api/admin/invitations',{method:'POST',body:{email:staff.email,role:'admin'}})).status,201);
 const token=await staffToken(edge.browser,staff);assert.equal((await call(token,'/api/session')).status,200);
 const staffContext=await edge.browser.newContext({viewport:{width:390,height:844}});contexts.push(staffContext);const staffPage=await staffContext.newPage();
 await staffPage.goto(admin+'/sign-in');await staffPage.fill('#username',staff.email);await staffPage.fill('#password',staff.password);await staffPage.click('#kc-login');
 // Staff sign in with their one-time code (the owned staff carry a TOTP credential), as the moderation-pages suite does.
 await fillStaffOtp(staffPage,staff);await staffPage.waitForURL(admin+'/',{timeout:30000});
 await staffPage.waitForLoadState('networkidle');const asset=await staffContext.request.get(await staffPage.locator('script[src*="skip-main"]').getAttribute('src').then(src=>new URL(src,admin).href));check(asset.status()===200&&/javascript/.test(asset.headers()['content-type']||''),'staff bypass asset is actual JavaScript');check((await asset.body()).length>0,'staff bypass asset has nonempty body');const skip=staffPage.locator('.skip-link');check(await skip.count()===1,'staff layout provides skip link');
 if(await skip.count()){await skip.focus();await staffPage.keyboard.press('Enter');await staffPage.waitForTimeout(300);check(await staffPage.evaluate(()=>document.activeElement?.id==='main-content'),'staff skip link moves focus to main');}
 for(const route of ['/','/accounts','/cases','/appeals','/media','/holds','/registry','/code-reports','/beta-scorecard','/beta']){
  await staffPage.goto(admin+route);await staffPage.waitForSelector('main h1');
  for(const width of [390,320]){await staffPage.setViewportSize({width,height:844});const problems=await staffPage.evaluate(audit);check(!problems.length,`staff ${route}@${width}: ${problems.join('; ')}`);}
 }
 await staffPage.evaluate(()=>document.documentElement.style.fontSize='200%');check(await staffPage.evaluate(()=>document.documentElement.scrollWidth<=innerWidth+1),'staff text resized200% at320px reflows');
 await staffPage.evaluate(()=>document.documentElement.style.fontSize='');if(await skip.count())await skip.focus();
 if(process.env.SWOOVR_SCREENSHOTS){await fs.mkdir(process.env.SWOOVR_SCREENSHOTS,{recursive:true});await staffPage.screenshot({path:path.join(process.env.SWOOVR_SCREENSHOTS,'staff-accessibility-320.png'),fullPage:false});}
 assert.equal(failures.length,0,failures.join('\n'));
 console.log(`PASS: expanded accessibility (${checks} checks; ${palettes.length*2} rendered theme modes, keyboard,200% text, reduced motion, forced colors,10 staff pages; D502 dialog focus, report received under Safety).`);
}finally{for(const context of contexts)await context.close();await edge.close();}})().catch(e=>{console.error(e.message);process.exitCode=1;});
